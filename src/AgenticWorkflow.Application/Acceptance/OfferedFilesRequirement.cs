using AgenticWorkflow.Application.Specifications;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Identity;

namespace AgenticWorkflow.Application.Acceptance;

/// <summary>
/// What approving a WHAT or a HOW proposal rests on besides the gate: the project files still say what it offered, and the preserved copy of those files can
/// be read back, so that what a person approves is what they were offered and can always be shown as it was.
/// </summary>
internal static class OfferedFilesRequirement
{
    /// <summary>Refuses, recording nothing, when the files no longer say what <paramref name="gate"/> offered or cannot be compared with it.</summary>
    /// <param name="gate">The proposal being approved.</param>
    /// <param name="stage">Its stage, as it is called.</param>
    /// <param name="currency">The files compared with the proposal's set just now.</param>
    /// <param name="changed">The refusal that says this stage's files changed.</param>
    public static void RequireCurrent(Gate gate, string stage, SpecificationCurrency currency, GateRefusal changed)
    {
        if (currency.IsCurrent)
            return;

        if (currency.Status == SpecificationCurrencyStatus.Unavailable)
        {
            throw new GateRefusedException(
                GateRefusal.WorkspaceUnavailable,
                $"The specification files could not be read ({currency.Describe()}), so {stage} proposal {gate.Id} cannot be approved. Nothing was recorded.");
        }

        throw new GateRefusedException(
            changed,
            $"The project files no longer say what {stage} proposal {gate.Id} offered ({currency.Describe()}), so it was not approved. Nothing was recorded. "
            + $"Restore the files to approve it, or request changes so that the {stage} is proposed again.");
    }

    /// <summary>Refuses, recording nothing, when a preserved copy of the files <paramref name="gate"/> offered is missing or not what its digest names.</summary>
    public static async Task RequirePreservedAsync(
        ISpecificationSnapshotStore snapshots,
        TaskId taskId,
        Gate gate,
        string stage,
        IEnumerable<string> bytesDigests,
        CancellationToken cancellationToken)
    {
        try
        {
            foreach (var digest in bytesDigests)
                await snapshots.ReadAsync(taskId, digest, cancellationToken).ConfigureAwait(false);
        }
        catch (SpecificationSnapshotUnavailableException e)
        {
            throw new GateRefusedException(
                GateRefusal.SnapshotUnavailable,
                $"The preserved copy of what {stage} proposal {gate.Id} offered cannot be read ({e.Message}), so it was not approved. Nothing was recorded; "
                + $"request changes so that the {stage} is proposed again.");
        }
    }
}
