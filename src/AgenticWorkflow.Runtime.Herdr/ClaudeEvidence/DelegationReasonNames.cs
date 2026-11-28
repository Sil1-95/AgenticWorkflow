using AgenticWorkflow.Core.Roles;

namespace AgenticWorkflow.Runtime.Herdr.ClaudeEvidence;

/// <summary>
/// The names the delegation tool and its record use for the reasons a Primary may give. <see cref="DelegationReasonCategory.UserForced"/> is not one of them: it is
/// the controller's own category for a delegation the person required.
/// </summary>
internal static class DelegationReasonNames
{
    private static readonly (string Name, DelegationReasonCategory Category)[] Known =
    [
        ("specialization", DelegationReasonCategory.Specialization),
        ("context_isolation", DelegationReasonCategory.ContextIsolation),
        ("context_capacity", DelegationReasonCategory.ContextCapacity),
        ("decomposition", DelegationReasonCategory.Decomposition),
        ("replacement", DelegationReasonCategory.Replacement),
    ];

    public static IReadOnlyList<string> All { get; } = [.. Known.Select(k => k.Name)];

    public static int MaxLength { get; } = Known.Max(k => k.Name.Length);

    public static string Of(DelegationReasonCategory category) => Known.First(k => k.Category == category).Name;

    /// <summary>The category <paramref name="name"/> stands for, or null when it stands for none.</summary>
    public static DelegationReasonCategory? Parse(string? name)
    {
        foreach (var known in Known)
        {
            if (known.Name == name)
                return known.Category;
        }

        return null;
    }
}
