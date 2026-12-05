using System.Text;
using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Identity;

namespace AgenticWorkflow.Cli.Reporting;

/// <summary>
/// How a proposal's review is told to a person: what changed first (against current truth, or since the revision they last reviewed), a new artifact as a concise outline,
/// and always where the whole artifact is. What they approve is the complete artifact and what it was made against, never this view.
/// </summary>
internal static class ProposalReviewText
{
    /// <param name="runId">The run, so the text can name the command that reads the whole artifact.</param>
    public static void Append(StringBuilder text, ProposalReview review, TaskId runId, string indent)
    {
        text.AppendLine($"{indent}Review of this {review.Stage} (what changed, so that nothing you already know is reread; approving binds the complete artifacts and what they were made against, not this view):");

        if (review.Reviewed is { } reviewed)
            text.AppendLine($"{indent}  This is proposal {review.Ordinal}; you decided proposal {reviewed} before. What changed since then comes first.");

        foreach (var kind in new[] { ReviewKind.SinceReviewed, ReviewKind.AgainstCurrent, ReviewKind.NewArtifact, ReviewKind.Reads })
        {
            foreach (var section in review.Sections.Where(s => s.Kind == kind))
            {
                text.AppendLine($"{indent}  {Format.Printable(section.Heading)}{(section.Path.Length == 0 ? string.Empty : $": {Format.Printable(section.Path)}")}");

                // A CRLF is a line break like any other here; a carriage return left on its own is still shown as the control character it is.
                foreach (var line in section.Body.Replace("\r\n", "\n").Split('\n').Where(l => l.Length > 0))
                    text.AppendLine($"{indent}    {Format.Printable(line)}");
            }
        }

        text.AppendLine($"{indent}  The whole of any file, as offered: aw spec show {runId} --artifact <path>   (all of them: --all)");
    }

    public static string Render(ProposalReview review, TaskId runId)
    {
        var text = new StringBuilder();

        Append(text, review, runId, string.Empty);

        return text.ToString();
    }
}
