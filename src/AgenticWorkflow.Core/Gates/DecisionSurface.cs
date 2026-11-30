using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using AgenticWorkflow.Core.Specifications;

namespace AgenticWorkflow.Core.Gates;

/// <summary>One decision that is a person's to make, with the file of the proposal that states it.</summary>
public sealed record SurfaceDecision
{
    public SurfaceDecision(string choice, string artifact, string? section = null)
    {
        Choice = DecisionSurface.Text(choice, nameof(choice), DecisionSurface.MaxChoiceLength);
        Artifact = SpecificationPaths.RequirePlain(artifact, nameof(artifact));
        Section = string.IsNullOrWhiteSpace(section) ? null : DecisionSurface.Text(section, nameof(section), DecisionSurface.MaxSectionLength);
    }

    /// <summary>The material choice or decision, in a statement a person can answer.</summary>
    public string Choice { get; }

    /// <summary>The file of the proposal's set that states it.</summary>
    public string Artifact { get; }

    /// <summary>The heading or section of that file, as the agent names it; null when it named none. It is not checked against the file.</summary>
    public string? Section { get; }
}

/// <summary>
/// What a person is asked to look at when approving a WHAT or a HOW: the decisions that are theirs, each pointing into the proposal's files, and optionally a
/// short summary. It is a bounded guide to those files, never their text, and an approval rests on the whole file set together with it.
/// </summary>
public sealed record DecisionSurface
{
    public const int MaxDecisions = 12;
    public const int MaxSummaryLength = 1000;
    public const int MaxChoiceLength = 500;
    public const int MaxSectionLength = 200;
    public const int MaxTotalLength = 6000;

    public DecisionSurface(string? summary, IEnumerable<SurfaceDecision> decisions)
    {
        Summary = string.IsNullOrWhiteSpace(summary) ? null : Text(summary, nameof(summary), MaxSummaryLength);
        Decisions = [.. Guard.NotNull(decisions, nameof(decisions))];

        if (Decisions.Length is 0 or > MaxDecisions)
            throw new ArgumentException($"A proposal names between 1 and {MaxDecisions} decisions (was {Decisions.Length}).", nameof(decisions));

        var total = (Summary?.Length ?? 0) + Decisions.Sum(d => d.Choice.Length + (d.Section?.Length ?? 0));
        if (total > MaxTotalLength)
            throw new ArgumentException($"A decision surface must not exceed {MaxTotalLength} characters in total (was {total}); the detail belongs in the project files.", nameof(decisions));
    }

    public string? Summary { get; }

    public ImmutableArray<SurfaceDecision> Decisions { get; }

    public bool Equals(DecisionSurface? other)
        => other is not null && Summary == other.Summary && Decisions.SequenceEqual(other.Decisions);

    public override int GetHashCode() => HashCode.Combine(Summary, Decisions.Length);

    /// <summary>
    /// SHA-256 (lowercase hex) of the identity of a file set and this surface over it, each part length-prefixed in a fixed order: what an approval binds.
    /// </summary>
    internal string BindingHash(string setIdentity)
    {
        var canonical = new StringBuilder();

        void Part(string name, string? text) => canonical.Append(name).Append(':').Append(text?.Length ?? -1).Append(':').Append(text).Append('\n');

        Part("set", setIdentity);
        Part("summary", Summary);

        foreach (var decision in Decisions)
        {
            Part("decision", decision.Choice);
            Part("artifact", SpecificationPaths.Identity(decision.Artifact));
            Part("section", decision.Section);
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString())));
    }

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
