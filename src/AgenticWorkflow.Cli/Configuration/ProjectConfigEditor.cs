using System.Security.Cryptography;
using System.Text;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Cli.Controller;
using AgenticWorkflow.Cli.State;
using AgenticWorkflow.Execution.Local;

namespace AgenticWorkflow.Cli.Configuration;

/// <summary>A project's configuration as it is to be edited: its choices and the fingerprint of the file they were read from, or why they cannot be.</summary>
internal sealed record ProjectConfigDocument(
    bool Ok,
    string State,
    string Workspace,
    string ConfigPath,
    string? Fingerprint,
    int? Version,
    ProjectChoices? Config,
    IReadOnlyList<string> Problems);

/// <summary>The complete configuration a person wants, and the fingerprint of the file they edited.</summary>
internal sealed record ProjectUpdate
{
    public string? ExpectedFingerprint { get; init; }

    public ProjectChoices? Config { get; init; }
}

/// <summary>What an update did. <see cref="Conflict"/> says the file was no longer the one that was edited, so nothing was written.</summary>
internal sealed record ProjectUpdateResult(
    bool Ok,
    string ConfigPath,
    string? Fingerprint,
    bool Changed,
    bool Conflict,
    IReadOnlyList<string> Problems);

/// <summary>What a creation did: the file it wrote, or why nothing was written.</summary>
internal sealed record ProjectInitResult(bool Ok, string? ConfigPath, IReadOnlyList<string> Problems);

/// <summary>
/// The one way the product writes a project's configuration (<see cref="ProjectConfigLocation"/>). A new file never replaces one; a change is validated as
/// <c>aw run</c> would read it, replaces the old file in a single step and only while that is still the file that was edited; whatever is refused leaves everything
/// as it was. Tasks are not touched: each works from what it recorded when it was created, and every write is recorded in the <see cref="ProjectConfigLedger"/>
/// so that no task under way mistakes it for its own work.
/// </summary>
internal sealed class ProjectConfigEditor(ProjectConfigLedger ledger, IImplementationStateProvider workspaceState)
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    public static ProjectConfigDocument Load(string workspace)
    {
        var path = ProjectConfigLocation.Of(workspace);

        try
        {
            var project = ProjectResolver.Resolve(workspace, workspace);

            return new ProjectConfigDocument(true, ProjectConfigState.Ready, project.Workspace, project.ConfigPath, project.ConfigSha256, ProjectConfig.CurrentVersion, ProjectChoices.From(project.Config), []);
        }
        catch (ConfigurationException e)
        {
            var state = File.Exists(path) ? ProjectConfigState.Invalid : ProjectConfigState.Missing;

            return new ProjectConfigDocument(false, state, workspace, path, null, null, null, e.Problems);
        }
    }

    /// <summary>Creates the configuration of a project that has none, where it belongs, with <paramref name="text"/>, which the caller has validated.</summary>
    public async Task<ProjectInitResult> CreateAsync(string workspace, string text, CancellationToken cancellationToken)
    {
        var path = ProjectConfigLocation.Of(workspace);

        ProjectInitResult NotCreated(params string[] problems) => new(false, null, problems);

        try
        {
            using var held = ControllerFileLock.TryAcquire(ledger.LockPath(workspace));

            if (held is null)
                return NotCreated("The project's configuration could not be locked: another change to it may be being saved. Try again.");

            if (File.Exists(path))
                return NotCreated($"'{path}' already exists. It was not changed.");

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);

            return await WriteAsync(workspace, path, null, Utf8.GetBytes(text), cancellationToken).ConfigureAwait(false)
                ? new ProjectInitResult(true, path, [])
                : NotCreated($"'{path}' already exists. It was not changed.");
        }
        catch (ConfigurationException e)
        {
            return NotCreated([.. e.Problems]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return NotCreated($"'{path}' could not be written: {e.Message}");
        }
    }

    public async Task<ProjectUpdateResult> UpdateAsync(string workspace, ProjectUpdate update, CancellationToken cancellationToken)
    {
        var path = ProjectConfigLocation.Of(workspace);

        if (!Directory.Exists(workspace))
            return Refused(path, $"The workspace '{workspace}' does not exist or is not a directory.");

        try
        {
            if (update.ExpectedFingerprint is not { Length: > 0 } expected || update.Config is not { } choices)
                return Refused(path, "An update names the fingerprint of the configuration it edited ('expectedFingerprint') and the complete new configuration ('config').");

            using var held = ControllerFileLock.TryAcquire(ledger.LockPath(workspace));

            if (held is null)
                return Refused(path, "The project's configuration could not be locked: another change to it may be being saved. Try again.");

            return await ReplaceAsync(workspace, path, expected, choices, cancellationToken).ConfigureAwait(false);
        }
        catch (ConfigurationException e)
        {
            return Refused(path, [.. e.Problems]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Refused(path, $"'{path}' could not be written: {e.Message} It was not changed.");
        }
    }

    private async Task<ProjectUpdateResult> ReplaceAsync(string workspace, string path, string expected, ProjectChoices choices, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
            return Conflicting(path, null, $"'{path}' no longer exists.");

        var original = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);

        if (!string.Equals(Fingerprint(original), expected, StringComparison.Ordinal))
            return Conflicting(path, Fingerprint(original), $"'{path}' changed since it was loaded.");

        var current = ProjectResolver.Resolve(workspace, workspace);
        var (text, problems) = ProjectConfigText.Build(choices, current.Config.Verification);

        if (text is null)
            return Refused(path, [.. problems]);

        var updated = ProjectConfigParser.Parse(text);

        // A save that changes nothing leaves the file as its author wrote it.
        if (ProjectConfigText.Write(ProjectChoices.From(updated)) == ProjectConfigText.Write(ProjectChoices.From(current.Config)))
            return new ProjectUpdateResult(true, path, expected, false, false, []);

        if (new FileInfo(path).LinkTarget is not null)
            return Refused(path, $"'{path}' is a link, so it is edited where it points, by hand.");

        var bytes = Utf8.GetBytes(text);

        if (!await WriteAsync(workspace, path, original, bytes, cancellationToken).ConfigureAwait(false))
            return Conflicting(path, null, $"'{path}' changed while the update was being saved.");

        return new ProjectUpdateResult(true, path, Fingerprint(bytes), true, false, []);
    }

    /// <summary>
    /// Puts <paramref name="replacement"/> in place in one step. <paramref name="original"/> is what the file must still hold, or null when there must be no file.
    /// False when that stopped being so meanwhile, in which case nothing was written.
    /// </summary>
    private async Task<bool> WriteAsync(string workspace, string path, byte[]? original, byte[] replacement, CancellationToken cancellationToken)
    {
        var previous = ledger.Find(workspace);
        var temporary = $"{path}.{Guid.NewGuid().ToString("N")[..8]}.tmp";
        var change = await DescribeAsync(workspace, path, temporary, original, replacement, cancellationToken).ConfigureAwait(false);
        var replaced = false;

        try
        {
            // Recorded before anything appears in the workspace, so that a task observing it at any moment recognises what it sees.
            if (change is not null)
                ledger.Record(workspace, change);

            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await stream.WriteAsync(replacement, cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            if (original is null ? File.Exists(path) : !(await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false)).AsSpan().SequenceEqual(original))
                return false;

            File.Move(temporary, path, overwrite: original is not null);
            replaced = true;
        }
        finally
        {
            File.Delete(temporary);

            if (!replaced && change is not null)
                ledger.Restore(workspace, previous);
        }

        if (change is not null)
            Settle(workspace, change with { AcceptedDigests = [GitImplementationStateProvider.ContentDigest(replacement)], TransientPath = null });

        return true;
    }

    /// <summary>The change as the ledger records it while it is being made, or null where the workspace cannot be observed (so no task works in it).</summary>
    private async Task<AuthorizedFileChange?> DescribeAsync(string workspace, string path, string temporary, byte[]? original, byte[] replacement, CancellationToken cancellationToken)
    {
        ImplementationState state;

        try
        {
            state = await workspaceState.CaptureAsync(workspace, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            return null;
        }

        var relative = ProjectConfigLocation.RelativeTo(workspace, path)!;
        var anchor = state.PathDigests.FirstOrDefault(p => string.Equals(p.Key, relative, StringComparison.OrdinalIgnoreCase)).Value;
        byte[][] accepted = original is null ? [replacement] : [original, replacement];

        return new AuthorizedFileChange(
            relative,
            state.BaseIdentity,
            anchor,
            [.. accepted.Select(content => GitImplementationStateProvider.ContentDigest(content))],
            ProjectConfigLocation.RelativeTo(workspace, temporary)!);
    }

    /// <summary>Forgets the replaced content. The file is already saved, and the wider record is still true, so failing to narrow it fails nothing.</summary>
    private void Settle(string workspace, AuthorizedFileChange change)
    {
        try
        {
            ledger.Record(workspace, change);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static string Fingerprint(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static ProjectUpdateResult Refused(string path, params string[] problems)
        => new(false, path, null, false, false, problems);

    private static ProjectUpdateResult Conflicting(string path, string? fingerprint, string what)
        => new(false, path, fingerprint, false, true, [$"{what} Nothing was written: load it again and make the change there."]);
}
