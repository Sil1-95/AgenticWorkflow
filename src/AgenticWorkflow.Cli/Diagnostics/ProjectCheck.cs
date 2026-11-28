using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Cli.Configuration;

namespace AgenticWorkflow.Cli.Diagnostics;

/// <summary>
/// When run inside a project (or given one with <c>--workspace</c>): that its configuration is valid and every profile its roles are bound to can run on this machine. A profile
/// a start does not need is a warning when it cannot, because it matters only once its role is wanted. Without a configuration in the folder there is nothing to check and
/// nothing is wrong.
/// </summary>
internal sealed class ProjectCheck : IDoctorCheck
{
    public Task<IReadOnlyList<DoctorCheck>> RunAsync(DoctorContext context, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<DoctorCheck>>(Check(context));

    private static List<DoctorCheck> Check(DoctorContext context)
    {
        var inspection = ProjectInspector.Inspect(context.Workspace, context.Workspace, context.Runtime);

        if (!inspection.WorkspaceExists)
            return [DoctorCheck.Fail("project", $"'{context.Workspace}' is not a folder")];

        if (inspection.ConfigState == ProjectConfigState.Missing)
        {
            return context.WorkspaceGiven
                ? [DoctorCheck.Warn("project", $"no {ProjectControlFiles.ConfigPath} in {context.Workspace}", "The cockpit's 'Set up this project' creates one.")]
                : [DoctorCheck.Pass("project", $"no {ProjectControlFiles.ConfigPath} in this folder (run 'aw doctor' inside a project to check its profiles)")];
        }

        if (inspection.ConfigState == ProjectConfigState.Invalid)
            return [DoctorCheck.Fail("project", $"{inspection.ConfigPath} is not valid: {string.Join("; ", inspection.Problems)}", "Fix the file, or see docs/configuration.md.")];

        var checks = new List<DoctorCheck> { DoctorCheck.Pass("project", $"{inspection.ConfigPath} is valid") };
        var project = inspection.Project!;
        var bound = new (string Role, string? Id)[]
        {
            ("primary", project.Roles.Primary),
            ("worker", project.Roles.Worker),
            ("reviewer", project.Roles.Reviewer),
            ("prover", project.Roles.Prover),
        };

        var delegationRequired = project.ExecutionStrategy == ExecutionStrategyWords.DelegateExecution;

        foreach (var (role, id) in bound.Where(binding => binding.Id is not null))
        {
            var neededToStart = role == "primary" || (role == "worker" && delegationRequired);

            var profile = inspection.Profiles.FirstOrDefault(p => p.Id == id);
            var name = $"profile {id} ({role})";

            if (profile is null)
                checks.Add(DoctorCheck.Fail(name, "not found in the project's profiles"));
            else if (profile.Usable)
                checks.Add(DoctorCheck.Pass(name, Describe(profile)));
            else
            {
                var problem = $"{Describe(profile)} cannot run here: {string.Join("; ", profile.Problems)}";
                const string Remedy = "Install or update the harness, or bind the role to another profile.";

                checks.Add(neededToStart ? DoctorCheck.Fail(name, problem, Remedy) : DoctorCheck.Warn(name, $"{problem} (needed only if the {role} is used)", Remedy));
            }
        }

        checks.AddRange(inspection.Prerequisites.Where(p => !p.Met).Select(p => DoctorCheck.Fail($"needs {p.Name}", p.Problem ?? "missing")));

        return checks;
    }

    private static string Describe(ProfileSummary profile)
        => $"{profile.Harness}, model {profile.Model ?? "native default"}, reasoning {profile.Reasoning ?? "native default"}";
}
