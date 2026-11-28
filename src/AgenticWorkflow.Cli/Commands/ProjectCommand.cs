using System.Text.Json;
using System.Text.Json.Serialization;
using AgenticWorkflow.Cli.Configuration;
using AgenticWorkflow.Cli.Reporting;
using AgenticWorkflow.Cli.State;

namespace AgenticWorkflow.Cli.Commands;

/// <summary>
/// <c>aw project inspect|init|config|update</c>: the typed project operations an integration (the Herdr cockpit) uses instead of reading or writing project files itself. Each prints one
/// JSON document. <c>inspect</c> and <c>config</c> are read-only. <c>init</c> creates the configuration of a workspace that has none from values a person confirmed, validated by the same
/// strict parser <c>aw run</c> uses, and never replaces a file. <c>update</c> replaces one, and only the one it was told it edited. Both write through <see cref="ProjectConfigEditor"/>.
/// Neither trusts the commands it writes: <c>trust-commands</c> and <c>untrust-commands</c> (<see cref="CommandTrustCommand"/>) are a person's separate decision.
/// </summary>
internal sealed class ProjectCommand(CliServices services)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.Never };

    public Task<int> ExecuteAsync(ProjectRequest request, CancellationToken cancellationToken)
        => request switch
        {
            ProjectInspectRequest inspect => Task.FromResult(Inspect(inspect)),
            ProjectInitRequest init => InitAsync(init, cancellationToken),
            ProjectConfigRequest config => Task.FromResult(Config(config)),
            ProjectUpdateRequest update => UpdateAsync(update, cancellationToken),
            ProjectTrustRequest trust => new CommandTrustCommand(services).TrustAsync(trust, cancellationToken),
            ProjectUntrustRequest untrust => Task.FromResult(new CommandTrustCommand(services).Untrust(untrust)),
            _ => throw new InvalidOperationException("Unhandled project request."),
        };

    private int Inspect(ProjectInspectRequest request)
    {
        Write(ProjectInspector.Inspect(request.Workspace, services.CurrentDirectory, services.RuntimeFactory, services.CommandTrust));

        return ExitCodes.Success;
    }

    private async Task<int> InitAsync(ProjectInitRequest request, CancellationToken cancellationToken)
    {
        var workspace = Resolved(request.Workspace);
        var (bytes, readProblem) = await RequestFile.ConsumeAsync(request.RequestFile, MaxRequestBytes, cancellationToken).ConfigureAwait(false);

        if (bytes is null)
            return Refuse([readProblem!]);

        if (!Directory.Exists(workspace))
            return Refuse([$"The workspace '{workspace}' does not exist or is not a directory."]);

        var (decoded, decodeProblems) = ProjectConfigText.Decode<ProjectChoices>(bytes);

        if (decoded is null)
            return Refuse(decodeProblems);

        var (text, problems) = ProjectConfigText.Build(decoded);

        if (text is null)
            return Refuse(problems);

        var result = await Editor().CreateAsync(workspace, text, cancellationToken).ConfigureAwait(false);
        Write(result);

        return result.Ok ? ExitCodes.Success : ExitCodes.UsageOrConfiguration;
    }

    private int Config(ProjectConfigRequest request)
    {
        var document = ProjectConfigEditor.Load(Resolved(request.Workspace));
        Write(document);

        return document.Ok ? ExitCodes.Success : ExitCodes.UsageOrConfiguration;
    }

    private async Task<int> UpdateAsync(ProjectUpdateRequest request, CancellationToken cancellationToken)
    {
        var workspace = Resolved(request.Workspace);
        var (bytes, readProblem) = await RequestFile.ConsumeAsync(request.RequestFile, MaxRequestBytes, cancellationToken).ConfigureAwait(false);
        var (update, decodeProblems) = bytes is null ? (null, [readProblem!]) : ProjectConfigText.Decode<ProjectUpdate>(bytes);

        var result = update is null
            ? new ProjectUpdateResult(false, ProjectConfigLocation.Of(workspace), null, false, false, decodeProblems)
            : await Editor().UpdateAsync(workspace, update, cancellationToken).ConfigureAwait(false);

        Write(result);

        if (result.Ok)
            return ExitCodes.Success;

        return result.Conflict ? ExitCodes.StaleWorkflowState : ExitCodes.UsageOrConfiguration;
    }

    private ProjectConfigEditor Editor()
        => new(ProjectConfigLedger.For(services.GetEnvironmentVariable, services.LocalApplicationData), services.Workspace);

    private string Resolved(string workspace) => Path.GetFullPath(workspace, services.CurrentDirectory).TrimEnd('\\', '/');

    private int Refuse(IReadOnlyList<string> problems)
    {
        Write(new ProjectInitResult(false, null, problems));

        return ExitCodes.UsageOrConfiguration;
    }

    private void Write(object value) => services.Out.Write(JsonSerializer.Serialize(value, Json) + "\n");

    private const int MaxRequestBytes = 64 * 1024;
}
