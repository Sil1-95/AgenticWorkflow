using AgenticWorkflow.Core.Specifications;

namespace AgenticWorkflow.Application.Specifications;

/// <summary>Whether the project files still say what a recorded WHAT set identifies.</summary>
public enum WhatCurrencyStatus
{
    Current,

    /// <summary>A file of the set is gone or says something else, or the change holds one the set does not.</summary>
    Drifted,

    /// <summary>The files could not be read, so nothing says they still do.</summary>
    Unavailable,
}

/// <summary>
/// The observed currentness of a recorded WHAT set. It is an observation made now, never part of the history, and anything but <see cref="WhatCurrencyStatus.Current"/>
/// counts against relying on the set.
/// </summary>
/// <param name="Status">What was found.</param>
/// <param name="Differences">What differs, or why the files could not be read; empty when current.</param>
public sealed record WhatCurrency(WhatCurrencyStatus Status, IReadOnlyList<string> Differences)
{
    public bool IsCurrent => Status == WhatCurrencyStatus.Current;

    /// <summary>The differences as one phrase.</summary>
    public string Describe() => string.Join(", ", Differences);

    /// <summary>Reads the files of <paramref name="recorded"/>'s change now and compares them with it.</summary>
    public static async Task<WhatCurrency> ObserveAsync(ISpecificationDocumentReader reader, string workspacePath, WhatArtifactSet recorded, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(recorded);

        IReadOnlyList<SpecificationDocument> documents;

        try
        {
            documents = await reader.ReadDocumentsAsync(workspacePath, SpecificationLayout.For(recorded.Change), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return new WhatCurrency(WhatCurrencyStatus.Unavailable, [$"the specification files could not be read: {e.Message}"]);
        }

        var differences = WhatSets.Differences(recorded, documents);

        return new WhatCurrency(differences.Count == 0 ? WhatCurrencyStatus.Current : WhatCurrencyStatus.Drifted, differences);
    }
}
