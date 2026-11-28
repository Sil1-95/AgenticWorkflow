using System.Text;
using AgenticWorkflow.Core.Revisions;

namespace AgenticWorkflow.Application.Direct;

/// <summary>The one spelling and rendering of a no-change conclusion, shared by the agents' prompts, the read model and the CLI.</summary>
public static class NoChangeText
{
    /// <summary>What every person-facing surface calls such a result, so it is never presented as implemented work.</summary>
    public const string Result = "No project change required";

    public static string CategoryName(NoChangeCategory category)
        => category == NoChangeCategory.AlreadySatisfied ? "already_satisfied" : "no_project_change_required";

    public static string Render(NoChangeDisposition disposition)
    {
        ArgumentNullException.ThrowIfNull(disposition);

        var text = new StringBuilder();

        text.AppendLine($"Result: {Result} ({CategoryName(disposition.Category)})");
        text.AppendLine($"Reason: {disposition.Rationale.Trim()}");
        text.Append($"Evidence: {disposition.Evidence.Trim()}");

        return text.ToString();
    }
}
