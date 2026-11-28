using System.Text;
using AgenticWorkflow.Execution.Local;
using AgenticWorkflow.Runtime.Herdr.ClaudeEvidence;

// The one executable AgenticWorkflow gives a native Claude Code session. Started by the harness in one of two ways:
//
//  - as a HOOK (PostToolUse / PostToolUseFailure / PostToolBatch of an AgenticWorkflow-owned session): observational, it records evidence in the controller's
//    channel (argument 0) and always exits 0. The one thing it ever prints is the harness's "stop this turn" answer, after it has durably recorded the
//    question of a session that asked one.
//  - as the GUARD (PreToolUse; the channel directory, "--guard", then any commands the session refuses besides the product's own): it refuses a command that
//    runs AgenticWorkflow's own command line or a prohibited command and, while the controller has the session locked against changes, every tool that could
//    change the project; otherwise it prints nothing. If it fails it exits with the harness's refusing code, so a tool it could not judge does not run.
//  - as the START mark (SessionStart; the channel directory, then "--started"): records that the session runs these hooks at all.
//  - as the workflow MCP SERVER (first argument "--mcp", then the channel directory): the stdio server through which the agent asks the workflow a question or
//    proposes its WHAT, with exactly the tools the channel's configuration says the session was given.
var utf8 = new UTF8Encoding(false);

if (args.Length > 0 && args[0] == ClaudeClarificationServer.ModeArgument)
{
    using var input = new StreamReader(Console.OpenStandardInput(), utf8);
    using var output = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true };

    return await ClaudeClarificationServer.RunAsync(input, output, args.Length > 1 ? args[1] : null);
}

using var stdin = new StreamReader(Console.OpenStandardInput(), utf8);
using var stdout = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true };

if (args.Length > 1 && args[1] == HooksStartedHook.ModeArgument)
{
    await stdin.ReadToEndAsync();   // the harness's payload is not needed, but is taken, so it never writes into a closed pipe

    return HooksStartedHook.Run(args[0]);
}

if (args.Length > 1 && args[1] == ToolGuardHook.ModeArgument)
{
    try
    {
        return await ToolGuardHook.RunAsync(args[0], stdin, stdout, args[2..]);
    }
    catch (Exception e)
    {
        Console.Error.WriteLine($"AgenticWorkflow: this tool call could not be checked ({e.GetType().Name}), so it was refused.");

        return ToolGuardHook.RefusalExitCode;
    }
}

return await ClaudeHookHandler.RunAsync(args, stdin, new GitImplementationStateProvider(), stdout: stdout);
