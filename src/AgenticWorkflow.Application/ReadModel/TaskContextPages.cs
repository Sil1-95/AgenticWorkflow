using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace AgenticWorkflow.Application.ReadModel;

/// <summary>One page of a task context, and where the next one begins.</summary>
/// <param name="Text">What the page says. It names <paramref name="NextCursor"/> when there is one, so a reader of the text alone loses nothing.</param>
/// <param name="NextCursor">What to ask for to read on, or null when this part is complete.</param>
public sealed record TaskContextPage(string Text, string? NextCursor);

/// <summary>
/// A <see cref="TaskContextView"/> served in pages, for a reader that takes one response at a time. The page size is a limit of one response and of nothing else:
/// a history of any length is read whole by following the cursors, every entry exactly once and unchanged, and nothing about a task depends on how long it is.
/// </summary>
public static class TaskContextPages
{
    /// <summary>The characters a page aims to stay within. A single entry, or the facts that open the current view, are never cut to meet it.</summary>
    public const int PageCharacters = 12_000;

    /// <summary>The task as it now stands, with the task as it was given.</summary>
    public const string CurrentSection = "current";

    /// <summary>Every change of the task's meaning since it was given.</summary>
    public const string HistorySection = "history";

    /// <summary>The current work: for a session, what it is there to do and may change, and what its role works from.</summary>
    public const string WorkSection = "work";

    /// <summary>What the facts that open the current view leave the original task at least, so every page moves on.</summary>
    private const int SmallestTaskPart = 4_000;

    private const string TaskCursor = "task:";
    private const string HistoryCursor = "history:";
    private const string WorkCursor = "work:";

    /// <summary>
    /// The page that <paramref name="cursor"/> names, or the first page of <paramref name="section"/> (<see cref="CurrentSection"/> when null) without one.
    /// </summary>
    /// <exception cref="ArgumentException">The section or the cursor is not one this reader gives, or the work changed since the cursor was given.</exception>
    public static TaskContextPage Read(TaskContextView view, string? section = null, string? cursor = null)
    {
        ArgumentNullException.ThrowIfNull(view);

        if (section is not (null or CurrentSection or HistorySection or WorkSection))
            throw new ArgumentException($"The view '{section}' is unknown; it is '{CurrentSection}', '{HistorySection}' or '{WorkSection}'.");

        if (string.IsNullOrEmpty(cursor))
        {
            return section switch
            {
                HistorySection => HistoryAfter(view, 0),
                WorkSection => WorkFrom(view, TaskContextText.WorkEntries(view), 0),
                _ => TaskFrom(view, 0),
            };
        }

        if (section is null or CurrentSection && Position(cursor, TaskCursor) is { } offset && offset > 0 && offset < view.OriginalTask.Length)
            return TaskFrom(view, offset);

        if (section is null or HistorySection && Position(cursor, HistoryCursor) is { } after)
            return HistoryAfter(view, after);

        if (section is null or WorkSection && cursor.StartsWith(WorkCursor, StringComparison.Ordinal))
            return WorkAt(view, cursor);

        throw Unknown(cursor);
    }

    /// <summary>
    /// A work cursor names an entry and the work it was given for: unlike the history, the work is replaced as the task moves, and pages of two states are never
    /// read as one.
    /// </summary>
    private static TaskContextPage WorkAt(TaskContextView view, string cursor)
    {
        var entries = TaskContextText.WorkEntries(view);

        if (cursor.Split('@') is not [var position, var stamp] || Position(position, WorkCursor) is not { } index || index <= 0)
            throw Unknown(cursor);

        if (stamp != Stamp(entries))
            throw new ArgumentException($"The work changed since the cursor '{cursor}' was given; read the view '{WorkSection}' again from the start.");

        return index < entries.Count ? WorkFrom(view, entries, index) : throw Unknown(cursor);
    }

    private static TaskContextPage WorkFrom(TaskContextView view, IReadOnlyList<string> entries, int start)
    {
        var text = new StringBuilder();

        if (start > 0)
            Append(text, $"Current work of task {view.TaskId} at semantic revision {view.SemanticRevision.Ordinal}, continued.");

        var end = start;

        while (end < entries.Count && (end == start || text.Length + entries[end].Length <= PageCharacters))
            Append(text, entries[end++]);

        var next = end < entries.Count ? $"{WorkCursor}{end}@{Stamp(entries)}" : null;

        Append(text, next is null
            ? "That is the end of the current work."
            : $"The current work continues. Read on with cursor \"{next}\".");

        return new TaskContextPage(text.ToString(), next);
    }

    private static string Stamp(IReadOnlyList<string> entries)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0', entries))).AsSpan(0, 6));

    private static ArgumentException Unknown(string cursor)
        => new($"The cursor '{cursor}' is not one this reader gave for that view; ask again without it to start from the beginning.");

    private static TaskContextPage TaskFrom(TaskContextView view, int start)
    {
        var text = new StringBuilder();

        if (start == 0)
        {
            Append(text, TaskContextText.Overview(view));

            if (view.History.Count > 0)
                Append(text, $"Read the changes with view \"{HistorySection}\".");

            if (view.Work is not null)
                Append(text, $"Read the state of the work with view \"{WorkSection}\".");
        }

        var end = EndOfPart(view.OriginalTask, start, Math.Max(PageCharacters - text.Length, SmallestTaskPart));
        var next = end < view.OriginalTask.Length ? $"{TaskCursor}{end}" : null;

        Append(text, TaskContextText.OriginalTask(view, start, end));

        if (next is not null)
            Append(text, $"The original task continues. Read on with cursor \"{next}\".");

        return new TaskContextPage(text.ToString(), next);
    }

    private static TaskContextPage HistoryAfter(TaskContextView view, int after)
    {
        var remaining = view.History.Where(e => e.Ordinal > after).ToList();

        if (remaining.Count == 0)
            return new TaskContextPage(TaskContextText.NoEntries(view, after), null);

        var text = new StringBuilder();
        Append(text, TaskContextText.HistoryHeading(view, after));

        var taken = 0;

        foreach (var entry in remaining)
        {
            var rendered = TaskContextText.Entry(entry);

            if (taken > 0 && text.Length + rendered.Length > PageCharacters)
                break;

            Append(text, rendered);
            taken++;
        }

        var next = taken < remaining.Count ? $"{HistoryCursor}{remaining[taken - 1].Ordinal}" : null;

        Append(text, next is null
            ? "That is the end of the history."
            : $"{remaining.Count - taken} later change(s) follow, up to semantic revision {remaining[^1].Ordinal}. Read on with cursor \"{next}\".");

        return new TaskContextPage(text.ToString(), next);
    }

    /// <summary>Where a part of at most <paramref name="room"/> characters ends: after a line where one ends late enough, never inside a surrogate pair.</summary>
    private static int EndOfPart(string text, int start, int room)
    {
        if (text.Length - start <= room)
            return text.Length;

        var end = start + room;
        var newline = text.LastIndexOf('\n', end - 1, room / 2);

        if (newline >= 0)
            return newline + 1;

        return char.IsHighSurrogate(text[end - 1]) ? end - 1 : end;
    }

    private static int? Position(string cursor, string prefix)
        => cursor.StartsWith(prefix, StringComparison.Ordinal)
           && int.TryParse(cursor.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var position)
            ? position
            : null;

    private static void Append(StringBuilder text, string section)
    {
        if (text.Length > 0)
            text.Append(Environment.NewLine).Append(Environment.NewLine);

        text.Append(section);
    }
}
