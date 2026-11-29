using System.Collections.Immutable;
using AgenticWorkflow.Core.Specifications;

namespace AgenticWorkflow.Core.Gates;

/// <summary>One decision that is a person's to make, with where the specification states it.</summary>
public sealed record WhatDecision
{
    public WhatDecision(string choice, string artifact, string? section = null)
    {
        Choice = WhatDecisionSurface.Text(choice, nameof(choice), WhatDecisionSurface.MaxChoiceLength);
        Artifact = SpecificationPaths.RequirePlain(artifact, nameof(artifact));
        Section = string.IsNullOrWhiteSpace(section) ? null : WhatDecisionSurface.Text(section, nameof(section), WhatDecisionSurface.MaxSectionLength);
    }

    /// <summary>The material choice or decision, in a statement a person can answer.</summary>
    public string Choice { get; }

    /// <summary>The file of the WHAT set that states it.</summary>
    public string Artifact { get; }

    /// <summary>The heading or section of that file, as the agent names it; null when it named none. It is not checked against the file.</summary>
    public string? Section { get; }
}

/// <summary>
/// What a person is asked to look at when approving a WHAT: the decisions that are theirs, each pointing into the specification, and optionally a short summary.
/// It is a bounded guide to the specification, never the specification itself, and an approval rests on the whole WHAT set together with it.
/// </summary>
public sealed record WhatDecisionSurface
{
    public const int MaxDecisions = 12;
    public const int MaxSummaryLength = 1000;
    public const int MaxChoiceLength = 500;
    public const int MaxSectionLength = 200;
    public const int MaxTotalLength = 6000;

    public WhatDecisionSurface(string? summary, IEnumerable<WhatDecision> decisions)
    {
        Summary = string.IsNullOrWhiteSpace(summary) ? null : Text(summary, nameof(summary), MaxSummaryLength);
        Decisions = [.. Guard.NotNull(decisions, nameof(decisions))];

        if (Decisions.Length is 0 or > MaxDecisions)
            throw new ArgumentException($"A WHAT proposal names between 1 and {MaxDecisions} decisions (was {Decisions.Length}).", nameof(decisions));

        var total = (Summary?.Length ?? 0) + Decisions.Sum(d => d.Choice.Length + (d.Section?.Length ?? 0));
        if (total > MaxTotalLength)
            throw new ArgumentException($"A WHAT decision surface must not exceed {MaxTotalLength} characters in total (was {total}); the detail belongs in the specification files.", nameof(decisions));
    }

    public string? Summary { get; }

    public ImmutableArray<WhatDecision> Decisions { get; }

    public bool Equals(WhatDecisionSurface? other)
        => other is not null && Summary == other.Summary && Decisions.SequenceEqual(other.Decisions);

    public override int GetHashCode() => HashCode.Combine(Summary, Decisions.Length);

    internal static string Text(string? value, string name, int maxLength)
    {
        Guard.NotBlank(value, name);

        if (value!.Length > maxLength)
            throw new ArgumentException($"The {name} must not exceed {maxLength} characters (was {value.Length}).", name);

        if (value.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')))
            throw new ArgumentException($"The {name} must not contain control characters.", name);

        return value;
    }
}
