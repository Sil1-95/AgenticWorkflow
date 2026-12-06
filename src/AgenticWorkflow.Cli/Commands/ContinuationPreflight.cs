using AgenticWorkflow.Application.Acceptance;
using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Application.Controller;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Cli.Configuration;
using AgenticWorkflow.Cli.Runtime;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Cli.Trust;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Roles;

namespace AgenticWorkflow.Cli.Commands;

/// <summary>
/// What every command that continues a run's agent work (<c>aw answer</c>, <c>aw approve</c>, <c>aw request-changes</c>, <c>aw continue</c>) checks before it changes
/// anything: the run's recorded execution settings can be trusted and the commands in them are trusted here, its prerequisites are met, the workspace is usable, and the
/// recorded agent conversation can be trusted. One definition, so a retry is held to exactly the rules the original continuation was and can never widen what the run is
/// allowed to do.
/// </summary>
internal static class ContinuationPreflight
{
    /// <summary>
    /// The execution settings the run was started with, from its own record: the project's configuration as it is now has no part in them. A run without a record that
    /// can be used is not continued (<see cref="RunStateProblem.Unreadable"/>); nothing is reconstructed. Nor is a run whose recorded commands are not trusted on this
    /// machine (<see cref="CommandsNotTrustedException"/>), which is why no continuation takes the settings any other way.
    /// </summary>
    public static RunSettings LoadTrustedSettings(CliServices services, RunStore store, TaskId runId)
    {
        var (metadata, metadataProblem) = store.ReadMetadata(runId);

        var settings = metadata is null
            ? throw RunStore.UnusableSettings(runId, metadataProblem!)
            : store.ReadSettings(runId, metadata);

        services.CommandTrust.RequireForTask(settings.Workspace, CommandPolicy.Of(settings));

        return settings;
    }

    /// <summary>
    /// What a continuation needs of the run's recorded bindings, checked before it records or starts anything: the Primary is bound (and the Worker where execution must be delegated),
    /// a stage that is due has the role it needs, the programs those roles run on are present, and each of their bindings can be launched exactly as recorded (its harness, its
    /// model, its reasoning). A binding that cannot be honoured is refused naming the profile and the value; nothing is replaced by the project's configuration as it is now.
    /// A binding the continuation does not need (<see cref="RoleRequirements.ToContinue"/>) is not asked about here.
    /// </summary>
    public static void RequireLaunchable(CliServices services, WorkflowTask task)
    {
        if (task.PrimaryBinding is null)
            throw Unbound(DirectPathRoles.PrimaryRoleId);

        if (task.WorkerBinding is null && !task.ExecutionStrategy.PrimaryMayExecute())
            throw Unbound(DirectPathRoles.WorkerRoleId);

        var required = RoleRequirements.ToContinue(task);

        var needed = RunBindings.From(task).All.Where(b => required.Contains(b.Role)).ToList();
        var unmet = services.RuntimeFactory.CheckPrerequisites([.. needed.Select(b => b.Execution.Harness).Distinct(StringComparer.Ordinal)]).Where(p => !p.IsMet).ToList();

        if (unmet.Count > 0)
            throw new ConfigurationException([.. unmet.Select(p => $"{p.Name}: {p.Problem}")]);

        foreach (var binding in needed)
        {
            if (!Harnesses.IsSupported(binding.Execution.Harness))
                throw new BindingRefusedException(ControllerErrorCodes.UnsupportedHarness, $"The run's '{binding.Role}' role is bound to profile '{binding.Profile}', whose harness '{binding.Execution.Harness}' this build cannot run. Nothing was started.");

            var problems = services.RuntimeFactory.ValidateExecution(binding.Profile, binding.Execution);

            if (problems.Count > 0)
                throw new BindingRefusedException(ControllerErrorCodes.UnsupportedConfiguration, $"The run's '{binding.Role}' role is bound to profile '{binding.Profile}', which cannot be launched as it was recorded: {string.Join("; ", problems)}. Nothing was started.");
        }

        if (task.IsReviewDue && !task.RoleBindings.ContainsKey(DirectPathRoles.ReviewerRoleId))
            throw MissingStage("reviewer", "an independent review is due");

        if (task.IsProveDue && !task.RoleBindings.ContainsKey(DirectPathRoles.ProverRoleId))
            throw MissingStage("prover", "a formal proof is due");
    }

    private static BindingRefusedException Unbound(RoleId role)
        => new(ControllerErrorCodes.MissingBinding, $"The run has no binding for its '{role}' role, so no agent can be started for it. Bind it with 'aw bind <run-id> --role {role} --profile <profile>'.");

    private static BindingRefusedException MissingStage(string role, string why)
        => new(ControllerErrorCodes.MissingBinding, $"The run needs its '{role}' role bound ({why}) and it has none; no profile was chosen for it. Bind it with 'aw bind <run-id> --role {role} --profile <profile>', then continue.");

    /// <summary>
    /// The workspace as it is now, with the specification files of <paramref name="layout"/> listed beside it when the task has them in force
    /// (<see cref="SpecificationLayout.InForceFor"/>); a workspace that cannot be observed cannot be worked in.
    /// </summary>
    public static async Task<ImplementationState> CaptureWorkspaceAsync(CliServices services, string workspace, SpecificationLayout? layout, CancellationToken cancellationToken)
    {
        try
        {
            return layout is not null
                ? await ((IWorkspaceStateProvider)services.Workspace).CaptureWithSpecificationAsync(workspace, layout, cancellationToken).ConfigureAwait(false)
                : await services.Workspace.CaptureAsync(workspace, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is InvalidOperationException or DirectoryNotFoundException)
        {
            throw new ConfigurationException($"The workspace cannot be used: {e.Message}");
        }
    }

    /// <summary>
    /// A kept baseline that does not list the task's specification files could not show what was written to them since, so work is not continued on it. Asked
    /// before a decision is recorded, never after.
    /// </summary>
    public static (ImplementationState? Baseline, string? Problem) UsableBaseline(SpecificationLayout? layout, (ImplementationState? Baseline, string? Problem) recorded)
        => recorded.Baseline is { } baseline && !WorkspaceChanges.ListsSelection(baseline, layout)
            ? (null, "it does not list the specification files of the task's layout")
            : recorded;

    /// <summary>
    /// What a continuation of <paramref name="pending"/> is judged against, or why it is refused. The kept baseline (<paramref name="usable"/>, as
    /// <see cref="UsableBaseline"/> gives it) is used when there is one. A due REVIEW or PROVE keeps the verified candidate as its baseline once its judge is about to start;
    /// without one, the workspace as it is now (<paramref name="current"/>) stands for it only while it still is that candidate: a changed workspace is never adopted. Any
    /// other work needs its kept baseline. The one definition <c>aw continue</c> acts on and <c>aw status</c> reports.
    /// </summary>
    public static (ImplementationState? Baseline, ContinuationRefusedException? Refusal) ScopeBaseline(
        PendingContinuation pending, WorkflowTask task, (ImplementationState? Baseline, string? Problem) usable, ImplementationState current)
    {
        if (usable.Baseline is { } kept)
            return (kept, null);

        if (pending.Kind is HumanInputKind.ReviewPending or HumanInputKind.ProvePending)
        {
            return WorkspaceChanges.IsAt(current, task.CurrentImplementationRevision!)
                ? (current, null)
                : (null, new ContinuationRefusedException(
                    ContinuationRefusal.CandidateChanged,
                    $"The workspace is no longer the verified candidate, so its verification does not apply and nothing was started. Restore the verified files, then 'aw continue {task.Id}'; "
                    + $"or 'aw abort {task.Id}' cancels the run."));
        }

        return (null, new ContinuationRefusedException(
            ContinuationRefusal.BaselineUnavailable,
            $"The workspace baseline of the requested changes cannot be used ({usable.Problem}), so the retry's scope cannot be judged and it was not started. "
            + $"Nothing was changed; 'aw abort {task.Id}' cancels the run."));
    }

    /// <summary>
    /// A recorded conversation that cannot be trusted is refused now: resuming it is unsafe and silently starting fresh would lose the context. (No record at
    /// all is fine: such a run continues in an explicit fresh session.)
    /// </summary>
    public static void RequireUsableConversation(CliServices services, RunStore store, TaskId runId, WorkflowTask task)
    {
        try
        {
            RequireConversationOf(new RunConversationStore(store, services.Clock), runId, task.PrimaryBinding);

            // The Worker's conversation is returned to only while a delegation is active.
            if (task.ActiveDelegation is not null)
                RequireConversationOf(new RunConversationStore(store, services.Clock, RunConversationStore.WorkerFileName), runId, task.WorkerBinding);
        }
        catch (InvalidAgentConversationException e)
        {
            throw new GateRefusedException(GateRefusal.ConversationUnusable, $"The run's recorded agent conversation cannot be used ({e.Message}). It was not resumed and no fresh session was started in its place.");
        }
    }

    /// <summary>A recorded conversation must be its role's own, under the profile the run recorded for it (not the one the configuration names today).</summary>
    private static void RequireConversationOf(RunConversationStore conversations, TaskId runId, RoleBinding? binding)
    {
        var recorded = conversations.Find(runId);

        if (recorded is not null && binding is not null && recorded.Conversation.Profile != binding.Profile.Id)
            throw new InvalidAgentConversationException($"it belongs to profile '{recorded.Conversation.Profile}', not '{binding.Profile.Id}'");
    }
}
