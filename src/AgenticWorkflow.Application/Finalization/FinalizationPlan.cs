using System.Security.Cryptography;
using System.Text;
using AgenticWorkflow.Core.Specifications;

namespace AgenticWorkflow.Application.Finalization;

/// <summary>Whether a promoted file is the current specification's WHAT or its HOW.</summary>
public enum FinalizationFileRole
{
    /// <summary><c>specs/&lt;capability&gt;/spec.md</c>: what the capability must do.</summary>
    What,

    /// <summary><c>specs/&lt;capability&gt;/design.md</c>: how the capability is designed.</summary>
    How,
}

/// <summary>What finalization does to one current specification file.</summary>
public enum FinalizationFileKind
{
    /// <summary>The file does not exist yet and is created.</summary>
    Create,

    /// <summary>The file exists and is replaced by the accepted effective one.</summary>
    Replace,

    /// <summary>The accepted effective file is byte for byte the current one; it is left as it is.</summary>
    Unchanged,
}

/// <summary>One current specification file finalization materializes: where it is, what it was and exactly what it becomes.</summary>
/// <param name="Path">Workspace-relative and '/'-separated: <c>&lt;root&gt;/specs/&lt;capability&gt;/spec.md</c> or <c>design.md</c>.</param>
/// <param name="Capability">The capability's name: the directory path under <c>specs</c>.</param>
/// <param name="Role">WHAT or HOW.</param>
/// <param name="Kind">What is done to the file.</param>
/// <param name="BeforeBytesDigest">The exact bytes the file holds now; null when it does not exist.</param>
/// <param name="AfterBytesDigest">The exact bytes it holds afterwards.</param>
/// <param name="After">Those bytes.</param>
public sealed record FinalizationFile(
    string Path,
    string Capability,
    FinalizationFileRole Role,
    FinalizationFileKind Kind,
    string? BeforeBytesDigest,
    string AfterBytesDigest,
    ReadOnlyMemory<byte> After)
{
    /// <summary>Whether the file is written at all.</summary>
    public bool IsWritten => Kind != FinalizationFileKind.Unchanged;
}

/// <summary>
/// What accepting a change will do to the specification workspace, derived from controller state and the files alone: which current specification files the
/// accepted effective WHAT and HOW become, which current files stay as they are, where the change is archived, and whatever stops it. Computing it writes nothing.
/// Its <see cref="Fingerprint"/> is a SHA-256 over all of that, so an acceptance that names it can only finalize exactly what the person was shown.
/// </summary>
public sealed class FinalizationPlan
{
    private const string Format = "agenticworkflow/finalization/v1";

    public FinalizationPlan(
        SpecificationChange change,
        string? whatIdentity,
        string? howIdentity,
        IEnumerable<FinalizationFile> files,
        IEnumerable<string> unaffected,
        IEnumerable<string> blockers)
    {
        Change = change ?? throw new ArgumentNullException(nameof(change));
        WhatIdentity = whatIdentity;
        HowIdentity = howIdentity;
        Files = [.. files.OrderBy(f => SpecificationPaths.Identity(f.Path), StringComparer.Ordinal)];
        Unaffected = [.. unaffected.OrderBy(SpecificationPaths.Identity, StringComparer.Ordinal)];
        Blockers = [.. blockers];
        Fingerprint = ComputeFingerprint();
    }

    /// <summary>The change being finalized.</summary>
    public SpecificationChange Change { get; }

    /// <summary>The identity of the approved WHAT set the plan rests on; null when the task has no WHAT.</summary>
    public string? WhatIdentity { get; }

    /// <summary>The identity of the approved HOW set the plan rests on; null when the task has no HOW.</summary>
    public string? HowIdentity { get; }

    /// <summary>Every current file the accepted change materializes, in path order, including those that stay as they are.</summary>
    public IReadOnlyList<FinalizationFile> Files { get; }

    /// <summary>Current specification files finalization does not touch, in path order.</summary>
    public IReadOnlyList<string> Unaffected { get; }

    /// <summary>Why finalization cannot proceed now; empty when it can.</summary>
    public IReadOnlyList<string> Blockers { get; }

    public bool IsBlocked => Blockers.Count > 0;

    /// <summary>The change's directory, which is moved to <see cref="ArchiveDirectory"/> after the promotion succeeded.</summary>
    public string ActiveDirectory => Change.Directory;

    public string ArchiveDirectory => Change.ArchiveDirectory;

    public string Fingerprint { get; }

    /// <summary>The files that are written.</summary>
    public IEnumerable<FinalizationFile> Writes => Files.Where(f => f.IsWritten);

    private string ComputeFingerprint()
    {
        var canonical = new StringBuilder(Format).Append('\n');
        canonical.Append("root\0").Append(SpecificationPaths.Identity(Change.Root)).Append('\n');
        canonical.Append("change\0").Append(SpecificationPaths.Identity(Change.Change)).Append('\n');
        canonical.Append("what\0").Append(WhatIdentity ?? string.Empty).Append('\n');
        canonical.Append("how\0").Append(HowIdentity ?? string.Empty).Append('\n');

        foreach (var file in Files)
        {
            canonical.Append("file\0").Append(SpecificationPaths.Identity(file.Path)).Append('\0').Append(file.Role).Append('\0').Append(file.Kind).Append('\0')
                .Append(file.BeforeBytesDigest ?? "none").Append('\0').Append(file.AfterBytesDigest).Append('\n');
        }

        foreach (var path in Unaffected)
            canonical.Append("unaffected\0").Append(SpecificationPaths.Identity(path)).Append('\n');

        canonical.Append("archive\0").Append(SpecificationPaths.Identity(ArchiveDirectory)).Append('\n');

        foreach (var blocker in Blockers)
            canonical.Append("blocker\0").Append(blocker).Append('\n');

        return "finalization-sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString())));
    }
}
