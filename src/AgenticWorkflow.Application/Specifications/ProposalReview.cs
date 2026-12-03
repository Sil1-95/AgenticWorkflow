using System.Text;
using AgenticWorkflow.Application.Finalization;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Specifications;

namespace AgenticWorkflow.Application.Specifications;

/// <summary>How a section of a proposal's review relates to what the person already knows.</summary>
public enum ReviewKind
{
    /// <summary>What changed since the revision of this proposal the person last reviewed.</summary>
    SinceReviewed,

    /// <summary>What the proposal changes against the current authoritative artifact it is based on.</summary>
    AgainstCurrent,

    /// <summary>An artifact with no current one to compare with: all of it is new, shown as a complete but concise outline.</summary>
    NewArtifact,

    /// <summary>What a proposal binds without changing: a current design it only reads.</summary>
    Reads,
}

/// <summary>One part of a proposal's review: where it is, what it compares and the text a person reads.</summary>
/// <param name="Path">The artifact it is about, workspace-relative.</param>
/// <param name="Capability">The capability the artifact belongs to; null for one that belongs to none (the proposal).</param>
/// <param name="Body">The text itself, bounded; the whole artifact is always available as offered.</param>
public sealed record ReviewSection(ReviewKind Kind, string Path, string? Capability, string Heading, string Body);

/// <summary>
/// What a person reads to decide a WHAT or HOW proposal without rereading what they already know: the change against current truth, or for a revised proposal
/// the change since the revision they last reviewed, and for a new artifact a concise outline. It is a view over the exact files: an approval binds the complete
/// resulting artifacts and what they were made against, never this.
/// </summary>
/// <param name="GateId">The gate this is the review of.</param>
/// <param name="Stage">"WHAT" or "HOW".</param>
/// <param name="Ordinal">This proposal's position among the stage's proposals, from 1.</param>
/// <param name="Reviewed">The ordinal of the earlier proposal of the stage the person already decided on, or null when this is the first.</param>
public sealed record ProposalReview(Guid GateId, string Stage, int Ordinal, int? Reviewed, IReadOnlyList<ReviewSection> Sections);

/// <summary>Builds <see cref="ProposalReview"/> from the gate and the run's preserved copies of the files it offered. Reads nothing else and writes nothing.</summary>
public static class ProposalReviewer
{
    /// <summary>The most lines one section shows before the rest is left to the full file.</summary>
    public const int MaxSectionLines = 120;

    private const int MaxOutlineHeadings = 40;
    private const int ProposalHeadLines = 30;

    public static async Task<ProposalReview> BuildAsync(WorkflowTask task, Gate gate, ISpecificationSnapshotStore snapshots, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentNullException.ThrowIfNull(snapshots);

        var isWhat = gate.What is not null;
        var stage = isWhat ? "WHAT" : "HOW";
        var kind = isWhat ? GateType.What : GateType.How;
        var proposals = task.Gates.Where(g => g.Type == kind).ToList();
        var ordinal = proposals.FindIndex(g => g.Id == gate.Id) + 1;
        var previous = proposals.Take(Math.Max(0, ordinal - 1)).LastOrDefault(g => task.DecisionFor(g.Id) is not null);
        var reader = new Reader(task.Id, snapshots, cancellationToken);
        var sections = new List<ReviewSection>();

        if (previous is not null)
            await SinceReviewedAsync(sections, reader, gate, previous, proposals.IndexOf(previous) + 1, cancellationToken).ConfigureAwait(false);

        if (gate.What is { } what)
            await WhatAsync(sections, reader, what.Artifacts).ConfigureAwait(false);
        else
            await HowAsync(sections, reader, gate.How!.Artifacts).ConfigureAwait(false);

        return new ProposalReview(gate.Id.Value, stage, ordinal, previous is null ? null : proposals.IndexOf(previous) + 1, sections);
    }

    // ---- WHAT ------------------------------------------------------------------------------------------------------------------

    private static async Task WhatAsync(List<ReviewSection> sections, Reader reader, WhatArtifactSet set)
    {
        var specs = $"{set.Change.Directory}/specs/";

        foreach (var proposal in set.Artifacts.Where(a => a.Role == WhatArtifactRole.ChangeProposal))
        {
            var text = await reader.TextAsync(proposal.BytesDigest).ConfigureAwait(false);

            sections.Add(new ReviewSection(ReviewKind.NewArtifact, proposal.Path, null, "Proposal (why, and what changes)", text is null ? Unavailable : Head(text, ProposalHeadLines)));
        }

        foreach (var delta in set.Artifacts.Where(a => a.Role == WhatArtifactRole.ChangeWhat))
        {
            var capability = delta.Path[specs.Length..^"/spec.md".Length];
            var current = set.Find($"{set.Change.CurrentDirectory}/{capability}/spec.md");
            var text = await reader.TextAsync(delta.BytesDigest).ConfigureAwait(false);

            if (text is null)
            {
                sections.Add(new ReviewSection(ReviewKind.AgainstCurrent, delta.Path, capability, $"Requirements of '{capability}'", Unavailable));
                continue;
            }

            var summary = RequirementDelta.Summarize(text);
            var body = new StringBuilder();

            if (summary is null)
                body.AppendLine("The change specification is not a requirement delta the controller can apply (it needs ## ADDED / MODIFIED / REMOVED Requirements).");
            else
                AppendRequirements(body, summary);

            if (current is null)
            {
                sections.Add(new ReviewSection(ReviewKind.NewArtifact, delta.Path, capability, $"New capability '{capability}': requirements it will have", body.ToString().TrimEnd()));
                continue;
            }

            var before = await reader.TextAsync(current.BytesDigest).ConfigureAwait(false);

            if (before is not null && summary is not null)
            {
                var merged = RequirementDelta.Merge(capability, before, text);

                if (merged.Succeeded)
                {
                    var diff = TextDiff.Unified(before, merged.Text!);
                    body.AppendLine().AppendLine("Effective specification against the current one:").Append(Bound(diff.Length == 0 ? "(no difference)\n" : diff));
                }
                else
                {
                    body.AppendLine().AppendLine("It does not apply to the current specification: " + string.Join("; ", merged.Problems));
                }
            }

            sections.Add(new ReviewSection(ReviewKind.AgainstCurrent, delta.Path, capability, $"Requirements of '{capability}' against the current specification", body.ToString().TrimEnd()));
        }
    }

    private static void AppendRequirements(StringBuilder body, DeltaSummary summary)
    {
        foreach (var (label, names) in new[] { ("ADDED", summary.Added), ("MODIFIED", summary.Modified), ("REMOVED", summary.Removed) })
        {
            if (names.Count > 0)
                body.AppendLine($"{label}: {string.Join("; ", names)}");
        }
    }

    // ---- HOW -------------------------------------------------------------------------------------------------------------------

    private static async Task HowAsync(List<ReviewSection> sections, Reader reader, HowArtifactSet set)
    {
        if (set.IsGeneric)
        {
            foreach (var design in set.Designs)
                sections.Add(new ReviewSection(ReviewKind.NewArtifact, design.Path, null, "Design (recorded before designs were capability-scoped)", await OutlineAsync(reader, design).ConfigureAwait(false)));
        }

        foreach (var target in set.Targets)
        {
            var proposed = await reader.TextAsync(target.Proposed.BytesDigest).ConfigureAwait(false);

            if (target.Base is null)
            {
                sections.Add(new ReviewSection(ReviewKind.NewArtifact, target.Proposed.Path, target.Capability, $"New design of '{target.Capability}' (it has no current design)", proposed is null ? Unavailable : Outline(proposed)));
                continue;
            }

            var before = await reader.TextAsync(target.Base.BytesDigest).ConfigureAwait(false);

            if (before is null || proposed is null)
            {
                sections.Add(new ReviewSection(ReviewKind.AgainstCurrent, target.Proposed.Path, target.Capability, $"Design of '{target.Capability}' against the current design", Unavailable));
                continue;
            }

            var diff = TextDiff.Unified(before, proposed);

            sections.Add(new ReviewSection(
                ReviewKind.AgainstCurrent,
                target.Proposed.Path,
                target.Capability,
                $"Design of '{target.Capability}' against the current design ({target.Base.Path}), which this becomes as written",
                diff.Length == 0 ? "(the proposed design says what the current design says)" : Bound(diff)));
        }

        foreach (var dependency in set.Dependencies)
            sections.Add(new ReviewSection(ReviewKind.Reads, dependency.Path, null, "Read only: a current design this one depends on; it is checked, never changed", string.Empty));
    }

    // ---- revised proposals -----------------------------------------------------------------------------------------------------

    private static async Task SinceReviewedAsync(List<ReviewSection> sections, Reader reader, Gate gate, Gate previous, int reviewed, CancellationToken cancellationToken)
    {
        var now = Files(gate);
        var before = Files(previous);
        var unchanged = new List<string>();

        foreach (var (path, digests) in now.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!before.TryGetValue(path, out var old))
            {
                var added = await reader.TextAsync(digests.Bytes).ConfigureAwait(false);

                sections.Add(new ReviewSection(ReviewKind.SinceReviewed, path, CapabilityOf(path), $"New since proposal {reviewed}", added is null ? Unavailable : Outline(added)));
            }
            else if (old.Text != digests.Text)
            {
                var from = await reader.TextAsync(old.Bytes).ConfigureAwait(false);
                var to = await reader.TextAsync(digests.Bytes).ConfigureAwait(false);

                sections.Add(new ReviewSection(ReviewKind.SinceReviewed, path, CapabilityOf(path), $"Changed since proposal {reviewed}", from is null || to is null ? Unavailable : Bound(TextDiff.Unified(from, to))));
            }
            else
            {
                unchanged.Add(path);
            }
        }

        foreach (var path in before.Keys.Where(p => !now.ContainsKey(p)).OrderBy(p => p, StringComparer.Ordinal))
            sections.Add(new ReviewSection(ReviewKind.SinceReviewed, path, CapabilityOf(path), $"No longer part of the proposal (it was in proposal {reviewed})", string.Empty));

        if (unchanged.Count > 0)
            sections.Add(new ReviewSection(ReviewKind.SinceReviewed, string.Empty, null, $"Unchanged since proposal {reviewed}", string.Join("\n", unchanged)));
    }

    /// <summary>The capability a specification file belongs to (<c>.../specs/&lt;capability&gt;/spec.md</c> or <c>design.md</c>), or null for one that belongs to none.</summary>
    private static string? CapabilityOf(string path)
    {
        var parts = path.Split('/');

        return parts.Length >= 3 && parts[^1] is "spec.md" or "design.md" && parts[^3] == "specs" ? parts[^2] : null;
    }

    private static Dictionary<string, (string Bytes, string Text)> Files(Gate gate)
        => gate.What is { } what
            ? what.Artifacts.Artifacts.ToDictionary(a => a.Path, a => (a.BytesDigest, a.TextDigest), StringComparer.Ordinal)
            : gate.How!.Artifacts.Artifacts.ToDictionary(a => a.Path, a => (a.BytesDigest, a.TextDigest), StringComparer.Ordinal);

    // ---- text ------------------------------------------------------------------------------------------------------------------

    private const string Unavailable = "(the run's preserved copy is unavailable)";

    private static async Task<string> OutlineAsync(Reader reader, HowArtifact artifact)
        => await reader.TextAsync(artifact.BytesDigest).ConfigureAwait(false) is { } text ? Outline(text) : Unavailable;

    /// <summary>The first lines of <paramref name="text"/>, up to <paramref name="lines"/>.</summary>
    private static string Head(string text, int lines)
    {
        var all = text.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n').Split('\n');

        return all.Length <= lines
            ? string.Join("\n", all)
            : string.Join("\n", all.Take(lines)) + $"\n(… {all.Length - lines} more line(s); the whole file is available as offered)";
    }

    /// <summary>The headings of <paramref name="text"/> with the size of each part: the whole shape of a new artifact without its body.</summary>
    private static string Outline(string text)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n').Split('\n');
        var outline = new StringBuilder().AppendLine($"{lines.Length} line(s); what it says is in the decisions and summary above, and the whole file is available as offered. Its sections:");
        var headings = new List<int>();
        var inFence = false;

        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].TrimStart().StartsWith("```", StringComparison.Ordinal))
                inFence = !inFence;
            else if (!inFence && lines[i].StartsWith('#'))
                headings.Add(i);
        }

        for (var i = 0; i < Math.Min(headings.Count, MaxOutlineHeadings); i++)
        {
            var end = i + 1 < headings.Count ? headings[i + 1] : lines.Length;

            outline.AppendLine($"  {lines[headings[i]].TrimEnd()}  ({end - headings[i] - 1} line(s))");
        }

        if (headings.Count == 0)
            outline.AppendLine("  (it has no headings)");

        return outline.ToString().TrimEnd();
    }

    private static string Bound(string text)
    {
        var lines = text.TrimEnd('\n').Split('\n');

        return lines.Length <= MaxSectionLines
            ? string.Join("\n", lines)
            : string.Join("\n", lines.Take(MaxSectionLines)) + $"\n(… {lines.Length - MaxSectionLines} more line(s); the whole file is available as offered)";
    }

    /// <summary>Reads preserved copies, answering null for one that cannot be read, so that a damaged copy shows as unavailable instead of failing the whole review.</summary>
    private sealed class Reader(Core.Identity.TaskId taskId, ISpecificationSnapshotStore snapshots, CancellationToken cancellationToken)
    {
        public async Task<string?> TextAsync(string bytesDigest)
        {
            try
            {
                return SpecificationText.Decode(await snapshots.ReadAsync(taskId, bytesDigest, cancellationToken).ConfigureAwait(false));
            }
            catch (SpecificationSnapshotUnavailableException)
            {
                return null;
            }
        }
    }
}

/// <summary>Specification files as text for a person to read.</summary>
public static class SpecificationText
{
    /// <summary>
    /// The text of a file: without a byte order mark, with its line breaks and tabs as they are and every other control character (a terminal escape sequence an agent
    /// could have written) shown as <c>?</c>.
    /// </summary>
    public static string Decode(ReadOnlySpan<byte> content)
    {
        var text = Encoding.UTF8.GetString(content.StartsWith(Encoding.UTF8.Preamble) ? content[Encoding.UTF8.Preamble.Length..] : content);

        return new string(text.Select(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t') ? '?' : c).ToArray());
    }
}
