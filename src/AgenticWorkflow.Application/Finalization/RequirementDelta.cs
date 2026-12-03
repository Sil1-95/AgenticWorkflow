namespace AgenticWorkflow.Application.Finalization;

/// <summary>The effective text of a capability's specification, or why the change's delta does not apply to it. Exactly one of the two is set.</summary>
/// <param name="Text">The effective specification with '\n' line endings; null when the delta does not apply.</param>
/// <param name="Problems">What prevents it, in words a person can act on; empty when <paramref name="Text"/> is set.</param>
public sealed record DeltaMergeResult(string? Text, IReadOnlyList<string> Problems)
{
    public bool Succeeded => Text is not null;
}

/// <summary>The requirements a change's specification delta adds, modifies and removes, by name, in the order it lists them.</summary>
public sealed record DeltaSummary(IReadOnlyList<string> Added, IReadOnlyList<string> Modified, IReadOnlyList<string> Removed);

/// <summary>
/// Applies a change's specification delta to the current specification of one capability, in the OpenSpec convention the WHAT is authored in: the delta lists
/// <c>## ADDED Requirements</c>, <c>## MODIFIED Requirements</c> and <c>## REMOVED Requirements</c> as <c>### Requirement: &lt;name&gt;</c> entries, and the current
/// specification keeps its requirements under <c>## Requirements</c>. A requirement is named by its heading and nothing else is interpreted.
/// <para>
/// The merge is deterministic and strict. It never guesses: a delta that does not fit what the current specification holds (it adds a requirement that exists,
/// or modifies or removes one that does not), a section it does not know and a requirement named twice are problems, not something to repair. Everything of the
/// current specification that the delta does not name is kept as it is. Fenced code is never read as a heading.
/// </para>
/// </summary>
public static class RequirementDelta
{
    private const string RequirementsTitle = "Requirements";
    private const string AddedTitle = "ADDED Requirements";
    private const string ModifiedTitle = "MODIFIED Requirements";
    private const string RemovedTitle = "REMOVED Requirements";
    private const string RequirementPrefix = "### Requirement:";

    /// <param name="capability">The capability's name, as its directory path under the specifications ('/'-separated).</param>
    /// <param name="current">The current specification, or null when the capability has none yet.</param>
    /// <param name="delta">The change's specification for the capability.</param>
    public static DeltaMergeResult Merge(string capability, string? current, string delta)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(capability);
        ArgumentNullException.ThrowIfNull(delta);

        var problems = new List<string>();
        var parsedDelta = ParseDelta(delta, problems);

        if (problems.Count > 0)
            return Fail(capability, problems);

        if (parsedDelta.Added.Count + parsedDelta.Modified.Count + parsedDelta.Removed.Count == 0)
            return Fail(capability, ["the change specification holds no added, modified or removed requirement"]);

        var names = parsedDelta.Added.Concat(parsedDelta.Modified).Select(b => b.Name).Concat(parsedDelta.Removed).ToList();

        foreach (var repeated in names.GroupBy(n => n, StringComparer.Ordinal).Where(g => g.Count() > 1))
            problems.Add($"requirement '{repeated.Key}' is named more than once in the change specification");

        if (problems.Count > 0)
            return Fail(capability, problems);

        return current is null ? Create(capability, parsedDelta) : Modify(capability, Normalize(current), parsedDelta);
    }

    /// <summary>What <paramref name="delta"/> adds, modifies and removes, or null when it is not a delta this reads (the same refusals as <see cref="Merge"/>).</summary>
    public static DeltaSummary? Summarize(string delta)
    {
        ArgumentNullException.ThrowIfNull(delta);

        var problems = new List<string>();
        var parsed = ParseDelta(delta, problems);

        return problems.Count > 0
            ? null
            : new DeltaSummary([.. parsed.Added.Select(b => b.Name)], [.. parsed.Modified.Select(b => b.Name)], parsed.Removed);
    }

    private static DeltaMergeResult Create(string capability, ParsedDelta delta)
    {
        if (delta.Modified.Count + delta.Removed.Count > 0)
        {
            return Fail(
                capability,
                [$"the capability has no current specification, so the change cannot modify or remove requirements of it ({string.Join(", ", delta.Modified.Select(b => b.Name).Concat(delta.Removed))})"]);
        }

        var lines = new List<string> { $"# {capability} Specification", string.Empty, $"## {RequirementsTitle}", string.Empty };

        foreach (var block in delta.Added)
            AppendBlock(lines, block.Lines);

        return new DeltaMergeResult(Join(lines), []);
    }

    private static DeltaMergeResult Modify(string capability, string current, ParsedDelta delta)
    {
        var lines = current.Split('\n');
        var sections = Sections(lines);
        var problems = new List<string>();
        var requirements = sections.Where(s => string.Equals(s.Title, RequirementsTitle, StringComparison.OrdinalIgnoreCase)).ToList();

        if (requirements.Count > 1)
            return Fail(capability, [$"the current specification has more than one '## {RequirementsTitle}' section"]);

        var existing = requirements.SingleOrDefault();
        var present = existing?.Blocks ?? [];

        foreach (var repeated in present.GroupBy(b => b.Name, StringComparer.Ordinal).Where(g => g.Count() > 1))
            problems.Add($"the current specification names requirement '{repeated.Key}' more than once");

        foreach (var added in delta.Added.Where(a => present.Any(p => p.Name == a.Name)))
            problems.Add($"requirement '{added.Name}' is added, but the current specification already has it");

        foreach (var modified in delta.Modified.Where(m => present.All(p => p.Name != m.Name)))
            problems.Add($"requirement '{modified.Name}' is modified, but the current specification has no such requirement");

        foreach (var removed in delta.Removed.Where(r => present.All(p => p.Name != r)))
            problems.Add($"requirement '{removed}' is removed, but the current specification has no such requirement");

        if (problems.Count > 0)
            return Fail(capability, problems);

        var output = new List<string>();

        if (existing is null)
        {
            output.AddRange(lines);
            TrimTrailingBlankLines(output);
            output.Add(string.Empty);
            output.Add($"## {RequirementsTitle}");
            output.Add(string.Empty);

            foreach (var block in delta.Added)
                AppendBlock(output, block.Lines);

            return new DeltaMergeResult(Join(output), []);
        }

        output.AddRange(lines.Take(existing.HeaderIndex + 1));
        output.AddRange(existing.Preamble);

        foreach (var block in present)
        {
            if (delta.Removed.Contains(block.Name))
                continue;

            if (delta.Modified.FirstOrDefault(m => m.Name == block.Name) is { } replacement)
            {
                EnsureBlankLine(output);
                AppendBlock(output, replacement.Lines);
            }
            else
            {
                output.AddRange(block.Lines);
            }
        }

        foreach (var block in delta.Added)
        {
            EnsureBlankLine(output);
            AppendBlock(output, block.Lines);
        }

        var rest = lines.Skip(existing.EndIndex).ToList();

        if (rest.Any(l => l.Length > 0))
        {
            EnsureBlankLine(output);
            output.AddRange(rest);
        }

        return new DeltaMergeResult(Join(output), []);
    }

    private static ParsedDelta ParseDelta(string delta, List<string> problems)
    {
        var added = new List<Block>();
        var modified = new List<Block>();
        var removed = new List<string>();

        foreach (var section in Sections(Normalize(delta).Split('\n')))
        {
            if (string.Equals(section.Title, AddedTitle, StringComparison.OrdinalIgnoreCase))
                added.AddRange(section.Blocks);
            else if (string.Equals(section.Title, ModifiedTitle, StringComparison.OrdinalIgnoreCase))
                modified.AddRange(section.Blocks);
            else if (string.Equals(section.Title, RemovedTitle, StringComparison.OrdinalIgnoreCase))
                removed.AddRange(section.Blocks.Select(b => b.Name));
            else
                problems.Add($"'## {section.Title}' is not a section a change specification may have (use '## {AddedTitle}', '## {ModifiedTitle}' or '## {RemovedTitle}')");
        }

        if (added.Concat(modified).FirstOrDefault(b => b.Lines.Skip(1).All(l => l.Trim().Length == 0)) is { } empty)
            problems.Add($"requirement '{empty.Name}' has no text");

        return new ParsedDelta(added, modified, removed);
    }

    /// <summary>The '## ' sections of a document in order, each with the requirement entries it holds. Text before the first section belongs to none.</summary>
    private static List<Section> Sections(string[] lines)
    {
        var sections = new List<Section>();
        var inFence = false;
        Section? section = null;
        List<string>? block = null;
        string? blockName = null;

        void CloseBlock()
        {
            if (block is not null && section is not null)
                section.Blocks.Add(new Block(blockName!, block));

            block = null;
            blockName = null;
        }

        void CloseSection(int end)
        {
            CloseBlock();

            if (section is not null)
                section.EndIndex = end;

            section = null;
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];

            if (IsFence(line))
                inFence = !inFence;

            var title = !inFence && !IsFence(line) ? SectionTitle(line) : null;

            if (title is not null)
            {
                CloseSection(i);
                section = new Section(title, i);
                sections.Add(section);
                continue;
            }

            if (section is null)
                continue;

            var name = !inFence && !IsFence(line) ? RequirementName(line) : null;

            if (name is not null)
            {
                CloseBlock();
                block = [line];
                blockName = name;
            }
            else if (block is not null)
            {
                block.Add(line);
            }
            else
            {
                section.Preamble.Add(line);
            }
        }

        CloseSection(lines.Length);

        return sections;
    }

    private static string? SectionTitle(string line)
        => line.StartsWith("## ", StringComparison.Ordinal) ? line[3..].Trim() : null;

    private static string? RequirementName(string line)
    {
        if (!line.StartsWith(RequirementPrefix, StringComparison.Ordinal))
            return null;

        // Whitespace inside the name is not significant: a requirement is the same requirement however it is spaced.
        return string.Join(' ', line[RequirementPrefix.Length..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static bool IsFence(string line)
    {
        var trimmed = line.TrimStart();

        return trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal);
    }

    private static void AppendBlock(List<string> output, IReadOnlyList<string> block)
    {
        var lines = block.ToList();
        TrimTrailingBlankLines(lines);
        output.AddRange(lines);
        output.Add(string.Empty);
    }

    private static void EnsureBlankLine(List<string> output)
    {
        if (output.Count > 0 && output[^1].Trim().Length > 0)
            output.Add(string.Empty);
    }

    private static void TrimTrailingBlankLines(List<string> lines)
    {
        while (lines.Count > 0 && lines[^1].Trim().Length == 0)
            lines.RemoveAt(lines.Count - 1);
    }

    private static string Join(List<string> lines)
    {
        TrimTrailingBlankLines(lines);

        return string.Join('\n', lines) + "\n";
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private static DeltaMergeResult Fail(string capability, IReadOnlyList<string> problems)
        => new(null, [.. problems.Select(p => $"{capability}: {p}")]);

    private sealed record ParsedDelta(IReadOnlyList<Block> Added, IReadOnlyList<Block> Modified, IReadOnlyList<string> Removed);

    private sealed record Block(string Name, IReadOnlyList<string> Lines);

    private sealed class Section(string title, int headerIndex)
    {
        public string Title { get; } = title;

        public int HeaderIndex { get; } = headerIndex;

        public int EndIndex { get; set; }

        /// <summary>The lines under the heading before the first requirement.</summary>
        public List<string> Preamble { get; } = [];

        public List<Block> Blocks { get; } = [];
    }
}
