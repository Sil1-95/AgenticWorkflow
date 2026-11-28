using System.Globalization;
using System.Text;

namespace AgenticWorkflow.Cli.Trust;

/// <summary>One check as a person reviews it: the command line with every argument distinct and visible, and where it starts (null is the project folder).</summary>
internal sealed record ReviewedCommand(string Command, string? WorkingDirectory);

/// <summary>
/// A command policy as a person reads it before trusting it, the same for the command line and for an integration: <c>aw project inspect</c> reports it as data, and
/// <c>aw project trust-commands</c> prints it. <see cref="Fingerprint"/> is what an approval of what was shown names.
/// </summary>
/// <param name="State"><c>not_required</c>, <c>trusted</c>, <c>untrusted</c> or <c>changed</c>.</param>
/// <param name="Checks">What the controller runs.</param>
/// <param name="AgentCommands">What the agent may run without asking, with whatever further arguments it adds.</param>
/// <param name="AgentRefusals">What the toolchain refuses besides the product's own refusals.</param>
internal sealed record CommandReview(
    string State,
    string Fingerprint,
    IReadOnlyList<ReviewedCommand> Checks,
    IReadOnlyList<string> AgentCommands,
    IReadOnlyList<string> AgentRefusals,
    string? Problem)
{
    public static CommandReview Of(CommandPolicy policy, CommandTrustStatus status)
        => new(
            Word(status.State),
            policy.Fingerprint,
            [.. policy.Checks.Select(c => new ReviewedCommand(CommandLineOf(c), c.WorkingDirectory is { } directory ? Visible(directory) : null))],
            [.. policy.AllowedTools.Select(RuleText)],
            [.. policy.DeniedTools.Select(RuleText)],
            status.Problem);

    public static string Word(CommandTrustState state) => state switch
    {
        CommandTrustState.NotRequired => "not_required",
        CommandTrustState.Trusted => "trusted",
        CommandTrustState.Untrusted => "untrusted",
        CommandTrustState.Changed => "changed",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Unknown trust state."),
    };

    /// <summary>The whole of what is being trusted, one entry per line; nothing is shortened.</summary>
    public string Describe()
    {
        var text = new StringBuilder();

        text.AppendLine("Verification checks AgenticWorkflow runs:");

        if (Checks.Count == 0)
            text.AppendLine("  none");

        foreach (var check in Checks)
            text.AppendLine($"  {check.Command}    (in {check.WorkingDirectory ?? "the project folder"})");

        text.AppendLine("Commands agents may run without asking, with any further arguments:");

        if (AgentCommands.Count == 0)
            text.AppendLine("  none beyond read-only Git inspection");

        foreach (var command in AgentCommands)
            text.AppendLine($"  {command}");

        if (AgentRefusals.Count > 0)
        {
            text.AppendLine("Also refused to agents:");

            foreach (var command in AgentRefusals)
                text.AppendLine($"  {command}");
        }

        text.AppendLine($"Fingerprint: {Fingerprint}");

        return text.ToString();
    }

    private static string CommandLineOf(PolicyCommand check) => string.Join(' ', check.Arguments.Prepend(check.Executable).Select(Quoted));

    /// <summary><c>Bash(dart format:*)</c> as the command it approves, <c>dart format</c>; a rule of another form is shown as it is.</summary>
    private static string RuleText(string rule)
    {
        const string Prefix = "Bash(";
        const string Suffix = ":*)";

        return Visible(rule.StartsWith(Prefix, StringComparison.Ordinal) && rule.EndsWith(Suffix, StringComparison.Ordinal)
            ? rule[Prefix.Length..^Suffix.Length]
            : rule);
    }

    /// <summary>One word of a command line: quoted when it would otherwise run into its neighbours or be missed.</summary>
    private static string Quoted(string word)
    {
        var visible = Visible(word);

        return word.Length > 0 && visible == word && !word.Any(c => char.IsWhiteSpace(c) || c is '"' or '\'')
            ? word
            : $"\"{visible.Replace("\"", "\\\"")}\"";
    }

    /// <summary>Characters that print as nothing, or reorder the text around them, are written as their code, so that what is read is what is run.</summary>
    private static string Visible(string text)
    {
        var visible = new StringBuilder(text.Length);

        foreach (var c in text)
        {
            var hidden = char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator
                or UnicodeCategory.ParagraphSeparator or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned
                || (c != ' ' && char.IsWhiteSpace(c));

            if (hidden)
                visible.Append(CultureInfo.InvariantCulture, $"\\u{(int)c:X4}");
            else
                visible.Append(c);
        }

        return visible.ToString();
    }
}
