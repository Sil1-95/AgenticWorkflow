using System.Text;
using AgenticWorkflow.Application.Finalization;
using AgenticWorkflow.Application.ReadModel;
using AgenticWorkflow.Cli.State;

namespace AgenticWorkflow.Cli.Reporting;

/// <summary>How what accepting does to the specification workspace is told to a person: the semantic result first, the identity of it as a detail.</summary>
internal static class FinalizationText
{
    /// <summary>The preview shown with a pending ACCEPT gate.</summary>
    public static string Preview(string runId, string gateId, FinalizationView view, string indent = "  ")
    {
        var text = new StringBuilder();

        if (view.AcceptanceEscalated)
            text.AppendLine($"{indent}This run is configured without acceptance. Your ACCEPT is required anyway, because accepting finalizes approved WHAT/HOW into the current specifications.");

        text.AppendLine($"{indent}On ACCEPT (the controller finalizes the specifications; no agent does):");

        if (view.Status == FinalizationStatus.Blocked)
        {
            text.AppendLine($"{indent}  BLOCKED, so ACCEPT is refused until you request changes:");

            foreach (var blocker in view.Blockers)
                text.AppendLine($"{indent}    - {blocker}");
        }

        foreach (var file in view.Files)
            text.AppendLine($"{indent}  {File(file.Role, file.Action)} {file.Path}");

        if (view.Files.Count == 0 && view.Status == FinalizationStatus.Ready)
            text.AppendLine($"{indent}  No current specification file changes.");

        text.AppendLine($"{indent}  Archives the change: {view.Change} -> {view.ArchiveTo}");
        text.AppendLine($"{indent}  {(view.UnaffectedCount == 0 ? "No other current specification files exist." : $"{view.UnaffectedCount} other current specification file(s) are not touched.")}");
        text.AppendLine($"{indent}  Details: {view.Fingerprint}");

        if (view.Status == FinalizationStatus.Ready)
            text.AppendLine($"{indent}  Accept exactly this preview (required): aw accept {runId} --gate {gateId} --finalization {view.Fingerprint}");

        return text.ToString();
    }

    /// <summary>Why the current specifications cannot be relied on while a finalization was interrupted, and what happens about it.</summary>
    /// <param name="runId">The run being reported: an ACCEPT that is another run's is said to be.</param>
    /// <param name="acceptedHere">Whether the run being reported has a recorded ACCEPT and is not completed, which a record that names no owner cannot say.</param>
    public static string Recovery(FinalizationRecoveryView view, string runId, bool acceptedHere = false, string indent = "")
    {
        var text = new StringBuilder();

        if (view.Completed)
        {
            text.AppendLine($"{indent}Specification finalization finished: the accepted run is completed, and only its leftover record is still to be removed.");
            text.AppendLine($"{indent}AgenticWorkflow removes it by itself before further work reads the specifications.");
            text.AppendLine($"{indent}Owner: {view.Owner}");

            return text.ToString();
        }

        if (view.Accepted && view.Owner != runId)
        {
            text.AppendLine($"{indent}Another task's ACCEPT is recorded (run {view.Owner}), and its specification finalization is {(view.NeedsPerson ? "blocked" : "not finished yet")}. Nothing is said here about an ACCEPT of this run.");
        }
        else if (view.Accepted)
        {
            text.AppendLine($"{indent}ACCEPT: approved. Your ACCEPT is recorded and stands.");
            text.AppendLine($"{indent}Finalization: interrupted. Workflow: not completed yet.");
        }
        else if (acceptedHere)
        {
            text.AppendLine($"{indent}ACCEPT: approved. Your ACCEPT is recorded and stands.");
            text.AppendLine($"{indent}Accepted, not completed; specification recovery is blocked.");
        }

        text.AppendLine($"{indent}Specification finalization was interrupted.");
        text.AppendLine($"{indent}Current specification files are not authoritative yet.");

        if (view.NeedsPerson)
        {
            text.AppendLine($"{indent}Automatic recovery stopped and needs you: {view.Conflict}");
            text.AppendLine($"{indent}Automatic retries have stopped.");

            // A record that cannot be read names no run to continue.
            if (view.Owner != RunFinalizationReader.UnknownOwner)
                text.AppendLine($"{indent}Repair is required. After the repair, 'aw continue {view.Owner}' or another recovery trigger resumes recovery.");

            if (view.ConflictPath is not null)
                text.AppendLine($"{indent}Conflicting file: {view.ConflictPath}");
        }
        else
        {
            text.AppendLine($"{indent}AgenticWorkflow must finish recovery before work can continue; the controller retries it by itself while it runs, and continuing the run, or deciding or starting a run in this project, finishes it first.");
            text.AppendLine(view.Accepted
                ? $"{indent}The accepted specifications will be completed exactly as accepted."
                : $"{indent}It was never accepted, so nothing was promoted and it will simply be discarded.");
        }

        text.AppendLine($"{indent}Owner: {view.Owner}");

        return text.ToString();
    }

    /// <summary>What is printed for an ACCEPT that is recorded and whose finalization did not finish.</summary>
    /// <param name="answeredByController">
    /// Whether a running controller recorded it, which then retries by itself. A command that ran in its own process promises nothing that needs a controller to be there.
    /// </param>
    public static string AcceptedNotCompleted(string runId, UnfinishedFinalization unfinished, bool answeredByController)
    {
        var text = new StringBuilder();

        text.AppendLine("ACCEPT RECORDED");
        text.AppendLine();
        text.AppendLine(unfinished.NeedsPerson
            ? "Your ACCEPT is recorded and stands. Finalization stopped and needs you; the run is not completed yet. Automatic retries have stopped."
            : "Your ACCEPT is recorded and stands. Finalization was interrupted and is still pending; the run is not completed yet.");
        text.AppendLine($"Run: {runId}");
        text.AppendLine($"What stopped it: {unfinished.Detail}");
        if (unfinished.UnexpectedFailure is not null)
            text.AppendLine($"'aw status {runId}' shows where the run stands.");

        text.AppendLine(unfinished.NeedsPerson
            ? $"'aw status {runId}' says what to repair; after that, 'aw continue {runId}' completes exactly what you accepted."
            : answeredByController
                ? $"Nothing is asked of you: the controller retries it by itself while it runs, and 'aw continue {runId}' tries at once."
                : $"The finalization is pending. A running controller retries it automatically, 'aw continue {runId}' tries immediately, and the next controller start also recovers it.");

        return text.ToString();
    }

    /// <summary>What accepting did, printed after it.</summary>
    public static string Result(FinalizationPlan plan)
    {
        var text = new StringBuilder();

        text.AppendLine("Specifications finalized by the controller:");

        foreach (var file in plan.Files)
            text.AppendLine($"  {File(file.Role, file.Kind)} {file.Path}");

        text.AppendLine($"  Archived the change: {plan.ActiveDirectory} -> {plan.ArchiveDirectory}");

        return text.ToString();
    }

    private static string File(FinalizationFileRole role, FinalizationFileKind kind)
        => $"{(role == FinalizationFileRole.What ? "WHAT" : "HOW ")} {kind switch { FinalizationFileKind.Create => "create ", FinalizationFileKind.Replace => "replace", _ => "keep   " }}";
}
