using AgenticWorkflow.Core.Roles;

namespace AgenticWorkflow.Core.Lifecycle;

/// <summary>
/// How a task's EXECUTE may be composed. It is chosen for the task and fixed in its first event. It alone says whether a Worker may exist; which profiles
/// are selected for the Primary and the Worker, and whether they differ, say nothing about it. It concerns execution only: an independent REVIEW or PROVE
/// the task requires happens under every strategy.
/// </summary>
public enum ExecutionStrategy
{
    /// <summary>The Primary works in its own session, and hands execution to a Worker only when a separate session has a concrete job.</summary>
    Adaptive,

    /// <summary>The Primary performs execution itself; no Worker is ever materialized.</summary>
    PrimaryOnly,

    /// <summary>The Primary owns the task, but the execution itself is always handed to a separate Worker conversation.</summary>
    DelegateExecution,
}

public static class ExecutionStrategies
{
    /// <summary>Under which authority the Primary may delegate execution, or null when the strategy forbids it.</summary>
    public static DelegationOrigin? DelegationOrigin(this ExecutionStrategy strategy) => strategy switch
    {
        ExecutionStrategy.Adaptive => Roles.DelegationOrigin.Adaptive,
        ExecutionStrategy.DelegateExecution => Roles.DelegationOrigin.UserForced,
        _ => null,
    };

    /// <summary>True when the Primary may change the workspace itself under this strategy.</summary>
    public static bool PrimaryMayExecute(this ExecutionStrategy strategy) => strategy != ExecutionStrategy.DelegateExecution;
}
