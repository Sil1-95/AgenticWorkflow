using System.Text.Json;
using AgenticWorkflow.Cli.Configuration;
using AgenticWorkflow.Cli.Reporting;
using AgenticWorkflow.Cli.Trust;

namespace AgenticWorkflow.Cli.Commands;

/// <summary>What <c>aw project trust-commands --json</c> answers: whether the commands are trusted now, and the review of them as they are.</summary>
internal sealed record CommandTrustResult(bool Ok, string Workspace, CommandReview? Commands, IReadOnlyList<string> Problems);

/// <summary>
/// <c>aw project trust-commands</c> and <c>untrust-commands</c>: a person's local decision about the commands a project defines (<see cref="CommandPolicy"/>). Trusting shows
/// the whole of what is approved first and takes an explicit confirmation, at the prompt or with <c>--yes</c>; it never follows from anything else, a saved configuration
/// included. Reading the project runs nothing of it. Nothing of a task is recorded or changed.
/// </summary>
internal sealed class CommandTrustCommand(CliServices services)
{
    private const string Confirmation = "yes";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<int> TrustAsync(ProjectTrustRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var project = ProjectResolver.Resolve(request.Workspace, services.CurrentDirectory);
            var policy = CommandPolicy.Of(project.Settings);
            var review = Review(project.Workspace, policy);

            if (request.Fingerprint is { } shown && !string.Equals(shown, policy.Fingerprint, StringComparison.Ordinal))
            {
                return Report(request, new CommandTrustResult(false, project.Workspace, review, ["The project's commands are not the ones that were reviewed. Review them again. Nothing was trusted."]),
                    ExitCodes.StaleWorkflowState);
            }

            if (policy.IsEmpty)
                return Report(request, new CommandTrustResult(true, project.Workspace, review, []), ExitCodes.Success, "This project defines no commands or command permissions, so there is nothing to trust.");

            if (!request.Json)
            {
                services.Out.WriteLine($"Project: {project.Workspace}");
                services.Out.WriteLine();
                services.Out.Write(review.Describe());
                services.Out.WriteLine();
            }

            if (review.State == CommandReview.Word(CommandTrustState.Trusted))
                return Report(request, new CommandTrustResult(true, project.Workspace, review, []), ExitCodes.Success, "These commands are already trusted on this machine.");

            if (!request.Yes && !await ConfirmedAsync(cancellationToken).ConfigureAwait(false))
            {
                return Report(request, new CommandTrustResult(false, project.Workspace, review, [services.IsTerminal
                    ? "Nothing was trusted."
                    : "Nothing was trusted. To confirm without a prompt, read the list above and run again with --yes."]), ExitCodes.UsageOrConfiguration);
            }

            services.CommandTrust.Approve(project.Workspace, policy);

            return Report(request, new CommandTrustResult(true, project.Workspace, Review(project.Workspace, policy), []), ExitCodes.Success,
                "Trusted on this machine. A change to any of these commands needs your review again.");
        }
        catch (ConfigurationException e) when (request.Json)
        {
            return Report(request, new CommandTrustResult(false, request.Workspace ?? services.CurrentDirectory, null, e.Problems), ExitCodes.UsageOrConfiguration);
        }
    }

    /// <summary>Needs no usable configuration: what was trusted can always be withdrawn.</summary>
    public int Untrust(ProjectUntrustRequest request)
    {
        var workspace = Path.GetFullPath(request.Workspace ?? services.CurrentDirectory, services.CurrentDirectory).TrimEnd('\\', '/');
        var revoked = services.CommandTrust.Revoke(workspace);

        services.Out.WriteLine($"Project: {workspace}");
        services.Out.WriteLine(revoked == 0
            ? "Nothing of this project was trusted on this machine."
            : $"Withdrawn: {revoked} approval(s). Tasks of this project run none of their commands until they are trusted again.");

        return ExitCodes.Success;
    }

    private CommandReview Review(string workspace, CommandPolicy policy) => CommandReview.Of(policy, services.CommandTrust.StatusOf(workspace, policy));

    /// <summary>True only when a person at a terminal types the confirmation.</summary>
    private async Task<bool> ConfirmedAsync(CancellationToken cancellationToken)
    {
        if (!services.IsTerminal)
            return false;

        services.Out.Write($"Type '{Confirmation}' to trust exactly these commands for this project on this machine: ");

        var answer = await services.Input.ReadLineAsync(cancellationToken).ConfigureAwait(false);

        return string.Equals(answer?.Trim(), Confirmation, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>One JSON document for a program; for a person, <paramref name="message"/> or what went wrong.</summary>
    private int Report(ProjectTrustRequest request, CommandTrustResult result, int exitCode, string? message = null)
    {
        if (request.Json)
        {
            services.Out.Write(JsonSerializer.Serialize(result, Json) + "\n");

            return exitCode;
        }

        if (message is not null)
            services.Out.WriteLine(message);

        foreach (var problem in result.Problems)
            services.Error.WriteLine(problem);

        return exitCode;
    }
}
