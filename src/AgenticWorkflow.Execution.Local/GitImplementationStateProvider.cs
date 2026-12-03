using System.Security.Cryptography;
using System.Text;
using AgenticWorkflow.Application.Execution;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Revisions;

namespace AgenticWorkflow.Execution.Local;

/// <summary>
/// Captures the exact working-tree state of a Git repository, read-only. The fingerprint is a SHA-256 over:
/// <list type="bullet">
/// <item>the commit <c>HEAD</c> points at,</item>
/// <item>every path whose working-tree content differs from HEAD (staged or not, tracked), and</item>
/// <item>every untracked, non-ignored file,</item>
/// </list>
/// each with a SHA-256 of its <em>content</em> (or <c>deleted</c>). Ignored files (build output, caches) are
/// deliberately excluded: they are not part of the implementation. The exception is the product's own control files
/// (<see cref="ProjectControlFiles"/>): what is in the reserved folder is observed even when ignored. File times, the
/// index state and permission bits are not read, so touching a file without changing it does not change the fingerprint,
/// and changing a single byte of any included file does.
/// <para>
/// A tracked file is also included when only the case of its name, or of a directory above it, differs from the recorded one: the recorded spelling as
/// <c>deleted</c> and the spelling on disk with its content. Git does not report this where it ignores case; names alone are read to find it
/// (<see cref="PathSpelling"/>).
/// </para>
/// <para>
/// Read-only: only <c>rev-parse</c>, <c>diff</c> and <c>ls-files</c> run, with <c>--no-optional-locks</c> and
/// <c>GIT_OPTIONAL_LOCKS=0</c>, so nothing is written to <c>.git</c> (no index refresh, no lock file). Never calls
/// <c>git add</c>, <c>stash</c>, <c>checkout</c>, <c>reset</c> or <c>commit</c>.
/// </para>
/// <para>
/// A file the product itself changed for a person (<see cref="IAuthorizedFileChanges"/>) is reported as it was before that change;
/// <see cref="ImplementationState.OnDiskFingerprint"/> is always the fingerprint of exactly what is there.
/// </para>
/// <para>
/// A partitioned capture under a <see cref="SpecificationLayout"/> lists that layout's artifacts in a <see cref="SpecificationManifest"/> read from the file system
/// (<see cref="SpecificationTreeReader"/>) and leaves those listed, and nothing else, out of the implementation. A deleted path is not listed, so it stays
/// implementation whatever its name. The implementation fingerprint is computed the same way either way, so without a layout, or where no artifact changed, both
/// captures agree. A capture with specification (<see cref="CaptureWithSpecificationAsync"/>) leaves nothing out: it is the plain capture with that manifest beside it.
/// </para>
/// </summary>
public sealed class GitImplementationStateProvider : IImplementationStateProvider, IWorkspaceStateProvider, ISpecificationDocumentReader
{
    public const string UnbornHead = "(unborn)";
    public const int MaxChangedPaths = 5000;

    private static readonly TimeSpan GitTimeout = TimeSpan.FromSeconds(60);
    private const int MaxGitOutputChars = 8_000_000;

    /// <summary>The list of every tracked path grows with the repository, not with what changed in it.</summary>
    private const int MaxTrackedListingChars = 64_000_000;

    private const string Deleted = "deleted";

    /// <summary>The reserved folder as a Git pathspec, matched without regard to case as Windows resolves it.</summary>
    private const string ControlFilesPathspec = ":(icase)" + ProjectControlFiles.ReservedDirectory;

    private readonly string _git;
    private readonly IAuthorizedFileChanges? _authorizedChanges;
    private readonly ISpecificationAuthority? _authority;

    /// <param name="authority">Says whether the current specification files can be read as the project's specifications; without it they always can.</param>
    public GitImplementationStateProvider(string gitExecutable = "git", IAuthorizedFileChanges? authorizedChanges = null, ISpecificationAuthority? authority = null)
    {
        if (string.IsNullOrWhiteSpace(gitExecutable))
            throw new ArgumentException("A git executable is required.", nameof(gitExecutable));

        _git = gitExecutable;
        _authorizedChanges = authorizedChanges;
        _authority = authority;
    }

    /// <summary>The digest a capture gives a file holding <paramref name="content"/>.</summary>
    public static string ContentDigest(ReadOnlySpan<byte> content) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(content));

    public async Task<ImplementationState> CaptureAsync(string workspacePath, CancellationToken cancellationToken = default)
        => (await ObserveAsync(workspacePath, null, leaveOutSpecification: false, cancellationToken).ConfigureAwait(false)).Implementation;

    public Task<WorkspaceState> CapturePartitionedAsync(string workspacePath, SpecificationLayout? layout, CancellationToken cancellationToken = default)
        => ObserveAsync(workspacePath, layout, leaveOutSpecification: true, cancellationToken);

    public async Task<ImplementationState> CaptureWithSpecificationAsync(string workspacePath, SpecificationLayout layout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(layout);

        var observed = await ObserveAsync(workspacePath, layout, leaveOutSpecification: false, cancellationToken).ConfigureAwait(false);

        return observed.Implementation with { Specification = observed.Specification };
    }

    public Task<IReadOnlyList<SpecificationDocument>> ReadDocumentsAsync(string workspacePath, SpecificationLayout layout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(layout);

        // While a finalization is interrupted the files on disk may be half-promoted: they are not read as the project's specifications.
        _authority?.RequireAvailable(workspacePath);

        var root = Path.GetFullPath(workspacePath);

        return Directory.Exists(root)
            ? SpecificationTreeReader.ReadDocumentsAsync(root, layout, cancellationToken)
            : throw new DirectoryNotFoundException($"Workspace '{root}' does not exist.");
    }

    private async Task<WorkspaceState> ObserveAsync(string workspacePath, SpecificationLayout? layout, bool leaveOutSpecification, CancellationToken cancellationToken)
    {
        var root = Path.GetFullPath(workspacePath);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Workspace '{root}' does not exist.");

        await EnsureRepositoryRootAsync(root, cancellationToken).ConfigureAwait(false);

        // Read before and after the digests: a change being saved meanwhile is then recognised whichever content the capture sees.
        var recordedBefore = _authorizedChanges?.Find(root);

        var head = await ReadHeadAsync(root, cancellationToken).ConfigureAwait(false);

        var changed = new SortedSet<string>(StringComparer.Ordinal);

        if (head != UnbornHead)
        {
            foreach (var path in await ListAsync(root, ["diff", "HEAD", "--name-only", "-z", "--no-renames", "--no-ext-diff"], cancellationToken).ConfigureAwait(false))
                changed.Add(path);
        }
        else
        {
            // No commit yet: every tracked (i.e. staged) file counts as changed.
            foreach (var path in await ListAsync(root, ["ls-files", "-z"], cancellationToken).ConfigureAwait(false))
                changed.Add(path);
        }

        foreach (var path in await ListAsync(root, ["ls-files", "--others", "--exclude-standard", "-z"], cancellationToken).ConfigureAwait(false))
            changed.Add(path);

        // The product's own control files are observed even where the project's ignore rules would hide them: no agent may change them unnoticed.
        foreach (var path in await ListAsync(root, ["ls-files", "--others", "--ignored", "--exclude-standard", "-z", "--", ControlFilesPathspec], cancellationToken).ConfigureAwait(false))
            changed.Add(path);

        // A path that is on disk under another spelling is gone under this one, whatever reading it by the old name would find.
        var respelled = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (listed, actual) in await FindRespelledAsync(root, changed, cancellationToken).ConfigureAwait(false))
        {
            respelled.Add(listed);
            changed.Add(listed);
            changed.Add(actual);
        }

        if (changed.Count > MaxChangedPaths)
            throw new InvalidOperationException($"The workspace has {changed.Count} changed paths; more than {MaxChangedPaths} is not a lightweight direct task.");

        var digests = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in changed)
            digests[path] = respelled.Contains(path) ? Deleted : await DigestAsync(root, path, cancellationToken).ConfigureAwait(false);

        var specification = layout is null ? null : await SpecificationTreeReader.ReadAsync(root, layout, cancellationToken).ConfigureAwait(false);

        if (specification is not null && leaveOutSpecification)
            LeaveOutSpecification(digests, specification);

        var onDisk = Fingerprint(head, digests);

        if (_authorizedChanges is not null)
            await LeaveOutAuthorizedChangeAsync(root, head, digests, [_authorizedChanges.Find(root), recordedBefore], cancellationToken).ConfigureAwait(false);

        var implementation = new ImplementationState(
            new ImplementationFingerprint(Fingerprint(head, digests)),
            head,
            digests)
        {
            OnDiskFingerprint = new ImplementationFingerprint(onDisk),
        };

        return new WorkspaceState(implementation, specification);
    }

    /// <summary>
    /// The tracked and the changed paths whose spelling on disk differs from the one Git gave: where it ignores case, the Windows default, Git reports no rename
    /// by case alone. Elsewhere it reports one itself, and nothing is looked for.
    /// </summary>
    private async Task<IReadOnlyList<(string Listed, string OnDisk)>> FindRespelledAsync(string root, IReadOnlyCollection<string> changed, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
            return [];

        var tracked = await ListAsync(root, ["ls-files", "-z"], cancellationToken, MaxTrackedListingChars).ConfigureAwait(false);

        return PathSpelling.FindRespelled(root, tracked.Concat(changed).Distinct(StringComparer.Ordinal), cancellationToken);
    }

    /// <summary>
    /// Takes out of the changed paths only the artifacts the manifest lists. Everything else stays implementation, including a deleted path with an artifact's name:
    /// the name cannot tell whether an artifact was there or something else (a submodule, say). A deleted tracked artifact therefore shows on both sides: it is
    /// missing from the manifest and is still an implementation change.
    /// </summary>
    private static void LeaveOutSpecification(SortedDictionary<string, string> digests, SpecificationManifest specification)
    {
        foreach (var path in digests.Keys.Where(k => specification.Find(k) is not null).ToList())
            digests.Remove(path);
    }

    /// <summary>Puts a file back to what it was before the product changed it, in the capture only, while it holds exactly what the product wrote.</summary>
    private static async Task LeaveOutAuthorizedChangeAsync(
        string root,
        string head,
        SortedDictionary<string, string> digests,
        IReadOnlyList<AuthorizedFileChange?> recorded,
        CancellationToken cancellationToken)
    {
        foreach (var change in recorded.OfType<AuthorizedFileChange>().Where(c => string.Equals(c.BaseIdentity, head, StringComparison.Ordinal)))
        {
            if (change.TransientPath is { } transient)
                Remove(digests, transient);

            var current = await DigestAsync(root, change.RelativePath, cancellationToken).ConfigureAwait(false);

            if (!change.AcceptedDigests.Contains(current, StringComparer.Ordinal))
                continue;

            Remove(digests, change.RelativePath);

            if (change.AnchorDigest is { } anchor)
                digests[change.RelativePath] = anchor;

            return;
        }
    }

    private static void Remove(SortedDictionary<string, string> digests, string path)
    {
        foreach (var key in digests.Keys.Where(k => string.Equals(k, path, StringComparison.OrdinalIgnoreCase)).ToList())
            digests.Remove(key);
    }

    internal static string Fingerprint(string head, IReadOnlyDictionary<string, string> digests)
    {
        var canonical = new StringBuilder("agenticworkflow/git-worktree/v1\n");
        canonical.Append("head=").Append(head).Append('\n');

        foreach (var (path, digest) in digests.OrderBy(d => d.Key, StringComparer.Ordinal))
            canonical.Append(path).Append('\0').Append(digest).Append('\n');

        return "git-worktree-sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString())));
    }

    private async Task EnsureRepositoryRootAsync(string root, CancellationToken cancellationToken)
    {
        var top = (await RunGitAsync(root, ["rev-parse", "--show-toplevel"], cancellationToken).ConfigureAwait(false)).Trim();

        if (!SamePath(top, root))
            throw new InvalidOperationException($"Workspace '{root}' must be the root of a Git repository (the root is '{top}').");
    }

    private async Task<string> ReadHeadAsync(string root, CancellationToken cancellationToken)
    {
        var result = await RunRawAsync(root, ["rev-parse", "--verify", "--quiet", "HEAD"], cancellationToken).ConfigureAwait(false);

        return result.ExitCode == 0 ? result.StdOut.Trim() : UnbornHead;
    }

    private async Task<IReadOnlyList<string>> ListAsync(string root, string[] arguments, CancellationToken cancellationToken, int maxOutputChars = MaxGitOutputChars)
    {
        var output = await RunGitAsync(root, arguments, cancellationToken, maxOutputChars).ConfigureAwait(false);

        return output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    private async Task<string> RunGitAsync(string root, string[] arguments, CancellationToken cancellationToken, int maxOutputChars = MaxGitOutputChars)
    {
        var result = await RunRawAsync(root, arguments, cancellationToken, maxOutputChars).ConfigureAwait(false);

        if (result.ExitCode != 0)
            throw new InvalidOperationException($"git {arguments[0]} failed (exit {result.ExitCode?.ToString() ?? "none"}): {FirstLine(result.StdErr)}");

        return result.StdOut;
    }

    /// <summary>
    /// Only observes: no index lock, and no file-system monitor. A repository's own settings may name a program as that monitor, which Git would then start merely
    /// to list the working tree.
    /// </summary>
    private static readonly string[] RepositoryNeutralOptions = ["-c", "core.fsmonitor=false", "--no-optional-locks"];

    private async Task<ProcessResult> RunRawAsync(string root, string[] arguments, CancellationToken cancellationToken, int maxOutputChars = MaxGitOutputChars)
    {
        var result = await ProcessExecutor.RunAsync(
            new ProcessSpec(
                _git,
                [.. RepositoryNeutralOptions, .. arguments],
                root,
                GitTimeout,
                GitEnvironment,
                maxOutputChars),
            cancellationToken).ConfigureAwait(false);

        if (result.StartError is not null)
            throw new InvalidOperationException($"Could not run git: {result.StartError}");

        if (result.TimedOut)
            throw new InvalidOperationException($"git {arguments[0]} timed out after {GitTimeout}.");

        if (result.OutputTruncated)
            throw new InvalidOperationException($"git {arguments[0]} produced more output than the capture limit.");

        return result;
    }

    internal static IReadOnlyDictionary<string, string?> GitEnvironment { get; } = new Dictionary<string, string?>
    {
        ["GIT_OPTIONAL_LOCKS"] = "0",
        ["GIT_TERMINAL_PROMPT"] = "0",
        ["GIT_DIR"] = null,
        ["GIT_WORK_TREE"] = null,
        ["GIT_INDEX_FILE"] = null,
    };

    private static async Task<string> DigestAsync(string root, string relativePath, CancellationToken cancellationToken)
    {
        var full = Path.GetFullPath(Path.Combine(root, relativePath));

        // A path from git must stay inside the workspace; never read outside it.
        if (!full.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"git reported a path outside the workspace: {relativePath}");

        var info = new FileInfo(full);

        if (info.LinkTarget is not null)
            return "link:" + info.LinkTarget;

        if (Directory.Exists(full))
            return "directory"; // a submodule or similar; its own content is not part of this repository's state

        if (!info.Exists)
            return Deleted;

        await using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, useAsync: true);
        return "sha256:" + Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
    }

    private static bool SamePath(string a, string b)
        => string.Equals(
            Path.GetFullPath(a).TrimEnd('/', '\\'),
            Path.GetFullPath(b).TrimEnd('/', '\\'),
            StringComparison.OrdinalIgnoreCase);

    private static string FirstLine(string text)
        => text.Split('\n', 2)[0].Trim();
}
