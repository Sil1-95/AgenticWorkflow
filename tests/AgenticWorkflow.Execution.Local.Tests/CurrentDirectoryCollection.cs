namespace AgenticWorkflow.Execution.Local.Tests;

/// <summary>Every test class that changes the process's current directory belongs here. The whole process shares it, so these classes run one after another, and never while another test runs.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class CurrentDirectoryCollection
{
    public const string Name = "CurrentDirectory";
}
