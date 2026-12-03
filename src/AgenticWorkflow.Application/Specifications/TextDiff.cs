using System.Text;

namespace AgenticWorkflow.Application.Specifications;

/// <summary>
/// A deterministic line diff in the unified style, for showing a person what changed between two texts without making them read what did not. It is a human decision
/// surface only: nothing decides or binds on it, and approvals rest on the exact files.
/// </summary>
public static class TextDiff
{
    /// <summary>The most lines of either side a diff is computed for; beyond it the texts are only described, never half-compared.</summary>
    public const int MaxLines = 3000;

    /// <summary>
    /// The differences between <paramref name="before"/> and <paramref name="after"/> as hunks of '+', '-' and context lines (line endings are not a difference),
    /// or an empty string when they say the same. Texts too large to compare are described by their sizes.
    /// </summary>
    public static string Unified(string before, string after, int context = 3)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        var a = Lines(before);
        var b = Lines(after);

        if (a.SequenceEqual(b, StringComparer.Ordinal))
            return string.Empty;

        if (a.Length > MaxLines || b.Length > MaxLines)
            return $"(too large to compare line by line: {a.Length} line(s) became {b.Length} line(s))\n";

        var script = Script(a, b);
        var output = new StringBuilder();
        var shown = new bool[script.Count];

        for (var i = 0; i < script.Count; i++)
        {
            if (script[i].Op == ' ')
                continue;

            for (var near = Math.Max(0, i - context); near <= Math.Min(script.Count - 1, i + context); near++)
                shown[near] = true;
        }

        for (var start = 0; start < script.Count; start++)
        {
            if (!shown[start])
                continue;

            var end = start;

            while (end + 1 < script.Count && shown[end + 1])
                end++;

            var hunk = script.GetRange(start, end - start + 1);

            output.Append("@@ -").Append(hunk[0].OldLine).Append(',').Append(hunk.Count(s => s.Op != '+'))
                .Append(" +").Append(hunk[0].NewLine).Append(',').Append(hunk.Count(s => s.Op != '-')).Append(" @@\n");

            foreach (var step in hunk)
                output.Append(step.Op).Append(step.Text).Append('\n');

            start = end;
        }

        return output.ToString();
    }

    /// <summary>The number of lines <paramref name="text"/> adds and removes relative to <paramref name="before"/>.</summary>
    public static (int Added, int Removed) Count(string before, string after)
    {
        var a = Lines(before);
        var b = Lines(after);

        if (a.Length > MaxLines || b.Length > MaxLines)
            return (b.Length, a.Length);

        var script = Script(a, b);

        return (script.Count(s => s.Op == '+'), script.Count(s => s.Op == '-'));
    }

    private static string[] Lines(string text)
    {
        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

        if (normalized.Length == 0)
            return [];

        return (normalized.EndsWith('\n') ? normalized[..^1] : normalized).Split('\n');
    }

    private readonly record struct Step(char Op, string Text, int OldLine, int NewLine);

    /// <summary>The edit script by longest common subsequence: for the same two texts always the same script.</summary>
    private static List<Step> Script(string[] a, string[] b)
    {
        var table = new int[a.Length + 1, b.Length + 1];

        for (var i = a.Length - 1; i >= 0; i--)
        {
            for (var j = b.Length - 1; j >= 0; j--)
                table[i, j] = a[i] == b[j] ? table[i + 1, j + 1] + 1 : Math.Max(table[i + 1, j], table[i, j + 1]);
        }

        var steps = new List<Step>();
        int x = 0, y = 0;

        while (x < a.Length || y < b.Length)
        {
            if (x < a.Length && y < b.Length && a[x] == b[y])
            {
                steps.Add(new Step(' ', a[x], x + 1, y + 1));
                x++;
                y++;
            }
            else if (x < a.Length && (y == b.Length || table[x + 1, y] >= table[x, y + 1]))
            {
                steps.Add(new Step('-', a[x], x + 1, y + 1));
                x++;
            }
            else
            {
                steps.Add(new Step('+', b[y], x + 1, y + 1));
                y++;
            }
        }

        return steps;
    }
}
