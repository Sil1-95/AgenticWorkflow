namespace AgenticWorkflow.Runtime.Herdr.ClaudeEvidence;

/// <summary>
/// The body of the hook process Claude Code starts when a managed session starts (<c>SessionStart</c>). It leaves one marker in the session's channel: proof
/// that this session really runs AgenticWorkflow's hooks (they are not disabled by a setting or a policy, and the program can be started). Without it a session
/// could neither report to the workflow nor be held back, so the controller does not use one. It prints nothing, because the harness would give that to the model.
/// </summary>
public static class HooksStartedHook
{
    /// <summary>The argument after the channel directory that starts the hook executable in this mode.</summary>
    public const string ModeArgument = "--started";

    public const string MarkerFile = "hooks.ready";

    /// <returns>Always 0: a marker that could not be written is reported by its absence.</returns>
    public static int Run(string channelDirectory)
    {
        try
        {
            File.WriteAllText(Path.Combine(channelDirectory, MarkerFile), string.Empty);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // the controller refuses the session
        }

        return 0;
    }

    internal static bool HasReported(string channelDirectory) => File.Exists(Path.Combine(channelDirectory, MarkerFile));
}
