using AgenticWorkflow.Application.Specifications;

namespace AgenticWorkflow.Application.Tests;

/// <summary>The deterministic diff a person reads instead of a whole design: exact about what changed, silent about what did not, and never a decision input.</summary>
public sealed class TextDiffTests
{
    [Fact]
    public void Texts_that_say_the_same_have_no_difference_whatever_their_line_endings()
    {
        Assert.Equal(string.Empty, TextDiff.Unified("a\nb\n", "a\r\nb\r\n"));
        Assert.Equal(string.Empty, TextDiff.Unified(string.Empty, string.Empty));
    }

    [Fact]
    public void A_change_is_a_hunk_of_removed_and_added_lines_with_context()
    {
        var before = "one\ntwo\nthree\nfour\nfive\nsix\nseven\neight\nnine\nten\n";
        var after = "one\ntwo\nthree\nfour\nFIVE\nsix\nseven\neight\nnine\nten\n";

        var diff = TextDiff.Unified(before, after, context: 1);

        Assert.Equal("@@ -4,3 +4,3 @@\n four\n-five\n+FIVE\n six\n", diff);
    }

    [Fact]
    public void Distant_changes_are_separate_hunks_and_the_lines_between_them_are_not_repeated()
    {
        var before = string.Join('\n', Enumerable.Range(1, 30).Select(n => $"line {n}")) + "\n";
        var after = before.Replace("line 2\n", "line two\n", StringComparison.Ordinal).Replace("line 29\n", "line twenty-nine\n", StringComparison.Ordinal);

        var diff = TextDiff.Unified(before, after, context: 1);

        Assert.Equal(2, diff.Split('\n').Count(l => l.StartsWith("@@", StringComparison.Ordinal)));
        Assert.DoesNotContain("line 15", diff);
        Assert.Contains("-line 2\n+line two\n", diff);
        Assert.Contains("-line 29\n+line twenty-nine\n", diff);
    }

    [Fact]
    public void A_new_or_emptied_text_is_all_additions_or_all_removals()
    {
        Assert.Equal("@@ -1,0 +1,2 @@\n+a\n+b\n", TextDiff.Unified(string.Empty, "a\nb\n"));
        Assert.Equal("@@ -1,2 +1,0 @@\n-a\n-b\n", TextDiff.Unified("a\nb\n", string.Empty));
        Assert.Equal((2, 0), TextDiff.Count(string.Empty, "a\nb\n"));
        Assert.Equal((1, 1), TextDiff.Count("a\nb\n", "a\nc\n"));
    }

    [Fact]
    public void The_same_two_texts_always_give_the_same_diff()
    {
        var before = "x\ny\nx\ny\nx\n";
        var after = "y\nx\ny\nx\ny\n";

        Assert.Equal(TextDiff.Unified(before, after), TextDiff.Unified(before, after));
    }

    [Fact]
    public void A_text_too_large_to_compare_is_described_and_never_half_compared()
    {
        var large = string.Concat(Enumerable.Range(0, TextDiff.MaxLines + 1).Select(n => $"{n}\n"));

        var diff = TextDiff.Unified(large, large + "more\n");

        Assert.StartsWith("(too large to compare line by line", diff, StringComparison.Ordinal);
        Assert.DoesNotContain("@@", diff);
    }
}
