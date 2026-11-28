using System.Text;
using AgenticWorkflow.Application.Direct;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Revisions;

namespace AgenticWorkflow.Cli.Reporting;

/// <summary>
/// A no-change conclusion as a person reads it, entirely from the replayed stream, so such a result is never presented as implemented work. Shared by the run
/// report, <c>aw status</c> and <c>aw accept</c>.
/// </summary>
internal static class NoChangeSection
{
    /// <summary>The conclusion that is current, or the latest one marked as history; nothing when the task never had one.</summary>
    public static void Append(StringBuilder text, WorkflowTask task, string indent = "")
    {
        if (task.NoChanges.IsEmpty)
            return;

        var current = task.CurrentNoChange;

        Append(text, task, current ?? task.NoChanges[^1], current is not null, indent);
    }

    public static void Append(StringBuilder text, WorkflowTask task, NoChangeDisposition disposition, bool current, string indent = "")
    {
        var stale = current ? string.Empty : " - STALE: the task or the workspace changed since; historical, it completes nothing";

        text.AppendLine($"{indent}Result: {NoChangeText.Result} ({NoChangeText.CategoryName(disposition.Category)}){stale}");
        text.AppendLine($"{indent}Reason: {Format.Bounded(disposition.Rationale, NoChangeDisposition.MaxRationaleLength)}");
        text.AppendLine($"{indent}Evidence: {Format.Bounded(disposition.Evidence, NoChangeDisposition.MaxEvidenceLength)}");

        if (current && task.HasMaterialImplementation)
            text.AppendLine($"{indent}Note: changes made earlier in this task remain in the working tree; the conclusion is that nothing further is required.");
    }
}
