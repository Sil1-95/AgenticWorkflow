using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Proofs;

namespace AgenticWorkflow.Application.Direct;

/// <summary>What the controller does when a fresh independent prover is due.</summary>
public enum ProofGate
{
    /// <summary>Start a fresh prover.</summary>
    Prove,

    /// <summary>The last proof of this very candidate could not establish a claim and the working agent had its one opportunity to make it establishable: nothing more can be asked of it, so evidence is required.</summary>
    InconclusiveEvidenceRequired,

    /// <summary>The working agent disputed a FAIL on an unchanged candidate, a fresh prover re-checked it once and found it failing again: the findings stand.</summary>
    FailedAfterDispute,
}

/// <summary>
/// The one rule for repeating a proof of a candidate that did not change, read from the authoritative history alone (the proofs over the current implementation revision and
/// contract), never from a counter or from conversation context, so it holds across a restart or <c>aw continue</c>.
/// <para>
/// A working agent that leaves the candidate unchanged after a non-passing proof has only one thing to say about it, and the workflow hears that once: a repair that changes files
/// is a new implementation revision (its proofs start again); an unchanged candidate is re-verified, and then a FAIL is adjudicated by exactly one more fresh prover (the dispute),
/// while an INCONCLUSIVE is not repeated at all, because lack of proof is not a reason to ask the same question again of the same candidate.
/// </para>
/// </summary>
public static class ProofAdjudication
{
    /// <summary>The proofs of the current contract over the current implementation revision, oldest first.</summary>
    public static IReadOnlyList<Proof> OverCurrentCandidate(WorkflowTask task)
    {
        ArgumentNullException.ThrowIfNull(task);

        if (task.CurrentProofContract is not { } contract || task.CurrentImplementationRevisionId is not { } implementation)
            return [];

        return [.. task.Proofs.Where(p => p.ContractId == contract.Id && p.ImplementationRevisionId == implementation)];
    }

    /// <summary>True when a FAIL of this candidate has already been followed by another proof of it: the one dispute re-check is spent.</summary>
    public static bool DisputeSpent(WorkflowTask task)
    {
        var proofs = OverCurrentCandidate(task);

        for (var i = 0; i < proofs.Count - 1; i++)
        {
            if (proofs[i].Verdict == ProofVerdict.Fail)
                return true;
        }

        return false;
    }

    /// <summary>What to do now that a fresh prover is due over the current, freshly verified candidate. A first proof of a candidate is always <see cref="ProofGate.Prove"/>.</summary>
    public static ProofGate GateBeforeProving(WorkflowTask task)
    {
        var proofs = OverCurrentCandidate(task);

        if (proofs.Count == 0)
            return ProofGate.Prove;

        return proofs[^1].Verdict switch
        {
            ProofVerdict.Inconclusive => ProofGate.InconclusiveEvidenceRequired,
            ProofVerdict.Fail when DisputeSpent(task) => ProofGate.FailedAfterDispute,
            _ => ProofGate.Prove,
        };
    }

    /// <summary>True when the latest proof is a FAIL that a re-check of the unchanged candidate has just confirmed: there is nothing left to adjudicate, only findings.</summary>
    public static bool FailureStands(WorkflowTask task)
    {
        var proofs = OverCurrentCandidate(task);

        return proofs.Count >= 2 && proofs[^1].Verdict == ProofVerdict.Fail && proofs.Take(proofs.Count - 1).Any(p => p.Verdict == ProofVerdict.Fail);
    }
}
