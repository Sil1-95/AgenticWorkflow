using AgenticWorkflow.Core.Identity;

namespace AgenticWorkflow.Core.Specifications;

/// <summary>
/// The authoritative intent a design was made against: the semantic revision it was proposed under and, where an artifact-backed WHAT was then in force, that
/// exact approval. A design always rests on an intent; it rests on a WHAT only where the task has one.
/// </summary>
public sealed record HowBasis
{
    public HowBasis(SemanticRevisionId intent, WhatBasis? what = null)
    {
        Intent = intent;
        What = what;
    }

    /// <summary>The semantic revision whose intent the design answers.</summary>
    public SemanticRevisionId Intent { get; }

    /// <summary>The approved WHAT the design was made against, or null when no artifact-backed WHAT was in force.</summary>
    public WhatBasis? What { get; }
}
