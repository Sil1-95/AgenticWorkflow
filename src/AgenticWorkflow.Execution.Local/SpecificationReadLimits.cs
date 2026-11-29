namespace AgenticWorkflow.Execution.Local;

/// <summary>
/// How much the controller reads into memory to observe specification artifacts. These are operational bounds on bytes, set far beyond anything a person writes
/// as a requirement; they say nothing about how long a WHAT may be.
/// </summary>
public static class SpecificationReadLimits
{
    /// <summary>The largest single specification artifact that is read.</summary>
    public const int MaxFileBytes = 4 * 1024 * 1024;

    /// <summary>The most one observation reads, all its artifacts together.</summary>
    public const int MaxObservationBytes = 32 * 1024 * 1024;
}
