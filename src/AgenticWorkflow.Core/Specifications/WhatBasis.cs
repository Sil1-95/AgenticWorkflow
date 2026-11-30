using AgenticWorkflow.Core.Identity;

namespace AgenticWorkflow.Core.Specifications;

/// <summary>
/// One exact approved WHAT, as what is designed against it depends on it: the gate that was approved, the semantic revision that approval created and the
/// identity of the files it approved. A later approval is another basis even when the files say the same; a change of line endings is not.
/// </summary>
public sealed record WhatBasis
{
    public WhatBasis(GateId gate, SemanticRevisionId revision, WhatSetFingerprint set)
    {
        Gate = gate;
        Revision = revision;
        Set = Guard.NotNull(set, nameof(set));
    }

    /// <summary>The approved WHAT gate.</summary>
    public GateId Gate { get; }

    /// <summary>The semantic revision the approval created.</summary>
    public SemanticRevisionId Revision { get; }

    /// <summary>The identity of the specification files that were approved.</summary>
    public WhatSetFingerprint Set { get; }
}
