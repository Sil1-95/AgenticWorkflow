namespace AgenticWorkflow.Execution.Local;

/// <summary>
/// Where a program named without a folder is looked for. Windows searches the current directory of the process that starts it before the search path, so a
/// <c>git.exe</c> a repository carries would run in place of Git merely because the product was started in that folder. The product turns that off for itself, once, at
/// startup; the commands it runs for a project keep the setting the person's own environment has.
/// </summary>
public static class ProgramSearch
{
    /// <summary>Windows' own switch: while it is set, the current directory is not searched.</summary>
    public const string Variable = "NoDefaultCurrentDirectoryInExePath";

    private static bool _applied;
    private static string? _inherited;

    /// <summary>Applies to every program this process starts from now on.</summary>
    public static void ExcludeCurrentDirectory()
    {
        if (_applied)
            return;

        _inherited = Environment.GetEnvironmentVariable(Variable);
        _applied = true;

        if (_inherited is null)
            Environment.SetEnvironmentVariable(Variable, "1");
    }

    /// <summary>Gives <paramref name="childEnvironment"/> the setting this process was started with.</summary>
    public static void Restore(IDictionary<string, string?> childEnvironment)
    {
        if (_applied)
            childEnvironment[Variable] = _inherited;
    }
}
