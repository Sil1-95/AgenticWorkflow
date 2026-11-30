using AgenticWorkflow.Core.Identity;

namespace AgenticWorkflow.Core.Revisions;

/// <summary>
/// Opaque, externally supplied identity of an exact implementation state (a tree hash, a snapshot hash, a
/// runtime revision, ...). Core stores it verbatim and never parses, normalizes or compares it for meaning.
/// </summary>
public sealed record ImplementationFingerprint
{
    public ImplementationFingerprint(string value) => Value = Guard.NotBlank(value, nameof(value));

    public string Value { get; }

    public override string ToString() => Value;
}

/// <summary>
/// Opaque, externally supplied identity of the exact specification files that were on disk beside an implementation state. A second identity, never part of
/// <see cref="ImplementationFingerprint"/>: the files may differ while the implementation is the same. Core stores it verbatim and only asks whether two are equal.
/// </summary>
public sealed record SpecificationStateFingerprint
{
    public SpecificationStateFingerprint(string value) => Value = Guard.NotBlank(value, nameof(value));

    public string Value { get; }

    public override string ToString() => Value;
}

/// <summary>
/// An exact implementation state that work or verification refers to. Distinct from
/// <see cref="SemanticRevision"/>: implementation-only changes (repairs, added tests, refactors) create these
/// and never a semantic revision. Within a task the lineage is linear: the first has no parent, each later one
/// has the previous current revision as its parent.
/// <para>
/// Every implementation revision permanently records the <see cref="SemanticRevisionId"/> that was current when
/// it was produced. A later semantic revision never changes it; the kernel only makes the relationship
/// observable (<c>CurrentImplementationRevision.SemanticRevisionId != CurrentSemanticRevisionId</c>) and
/// attaches no meaning to the difference.
/// </para>
/// </summary>
public sealed record ImplementationRevision
{
    public ImplementationRevision(
        ImplementationRevisionId id,
        TaskId taskId,
        SemanticRevisionId semanticRevisionId,
        ImplementationFingerprint fingerprint,
        ImplementationRevisionId? parentId,
        DateTimeOffset createdAt,
        SpecificationStateFingerprint? specification = null)
    {
        if (parentId == id)
            throw new InvalidRevisionLineageException("An implementation revision cannot be its own parent.");

        Id = id;
        TaskId = taskId;
        SemanticRevisionId = semanticRevisionId;
        Fingerprint = Guard.NotNull(fingerprint, nameof(fingerprint));
        ParentId = parentId;
        CreatedAt = createdAt;
        Specification = specification;
    }

    public ImplementationRevisionId Id { get; }

    public TaskId TaskId { get; }

    /// <summary>The semantic revision this implementation state was produced against.</summary>
    public SemanticRevisionId SemanticRevisionId { get; }

    public ImplementationFingerprint Fingerprint { get; }

    public ImplementationRevisionId? ParentId { get; }

    public DateTimeOffset CreatedAt { get; }

    /// <summary>The specification files observed with this state, or null when none were listed: the task had no WHAT or HOW stage yet, or has no place for their files.</summary>
    public SpecificationStateFingerprint? Specification { get; }

    /// <summary>
    /// True when <paramref name="later"/> records the state this one recorded: the same implementation beside the same specification files. A state recorded without
    /// specification files listed says nothing about them, so any later state of that implementation is the same one.
    /// </summary>
    public bool IsSameStateAs(ImplementationRevision later)
        => Fingerprint == Guard.NotNull(later, nameof(later)).Fingerprint && (Specification is null || Specification == later.Specification);
}
