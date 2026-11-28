using AgenticWorkflow.Core.Lifecycle;

namespace AgenticWorkflow.Cli.Configuration;

/// <summary>
/// The words a person uses for a task's execution strategy, in <c>agenticworkflow.json</c> (<c>"executionStrategy"</c>) and on <c>aw run --execution</c>. They map one to
/// one onto Core's <see cref="ExecutionStrategy"/>.
/// </summary>
internal static class ExecutionStrategyWords
{
    public const string Adaptive = "adaptive";
    public const string PrimaryOnly = "primary_only";
    public const string DelegateExecution = "delegate_execution";

    public static IReadOnlyList<string> All { get; } = [Adaptive, PrimaryOnly, DelegateExecution];

    public static string KnownWords { get; } = string.Join(", ", All.Select(word => $"'{word}'"));

    public static ExecutionStrategy? Parse(string word) => word switch
    {
        Adaptive => ExecutionStrategy.Adaptive,
        PrimaryOnly => ExecutionStrategy.PrimaryOnly,
        DelegateExecution => ExecutionStrategy.DelegateExecution,
        _ => null,
    };

    /// <summary>The word for a strategy, as it is written in configuration and on the command line.</summary>
    public static string Word(ExecutionStrategy strategy) => strategy switch
    {
        ExecutionStrategy.PrimaryOnly => PrimaryOnly,
        ExecutionStrategy.DelegateExecution => DelegateExecution,
        _ => Adaptive,
    };

    /// <summary>How a person reads the strategy in output (<c>aw run</c>, <c>aw status</c>, <c>aw show</c>).</summary>
    public static string Describe(ExecutionStrategy strategy) => strategy switch
    {
        ExecutionStrategy.PrimaryOnly => "primary only (the Primary performs the work; no Worker)",
        ExecutionStrategy.DelegateExecution => "delegate execution (a Worker performs the work the Primary hands over)",
        _ => "adaptive (the Primary performs the work and delegates only for a concrete reason)",
    };
}
