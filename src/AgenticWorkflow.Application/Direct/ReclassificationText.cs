using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Revisions;

namespace AgenticWorkflow.Application.Direct;

/// <summary>The one way a recorded reclassification is described to agents: only an approval that existed is said to be invalidated.</summary>
internal static class ReclassificationText
{
    /// <summary>What became of the stage <paramref name="reclassification"/> names, as the end of a sentence about the record of it.</summary>
    public static string Effect(WorkflowTask task, Reclassification reclassification)
        => task.Reopens(reclassification)
            ? $"the approved {reclassification.StageName} is invalidated"
            : $"a human-approved {reclassification.StageName} is now required";
}
