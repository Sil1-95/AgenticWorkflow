using AgenticWorkflow.Cli;
using AgenticWorkflow.Execution.Local;

// Before anything is looked up: a program the workspace carries must not stand in for Git, a harness or Herdr because aw was started in that folder.
ProgramSearch.ExcludeCurrentDirectory();

// Composition root of the product. The first Ctrl+C asks the run to stop cleanly (the agent session this run started is stopped, the
// isolated Herdr core is released, the outcome is recorded); a second one ends the process immediately.
var services = CliServices.Production();
using var interrupt = new CancellationTokenSource();
var presses = 0;

Console.CancelKeyPress += (_, e) =>
{
    if (Interlocked.Increment(ref presses) > 1)
        return;

    e.Cancel = true;
    services.Error.WriteLine("Interrupted: stopping the agent session and cleaning up (press Ctrl+C again to exit immediately).");

    try
    {
        interrupt.Cancel();
    }
    catch (ObjectDisposedException)
    {
        // the app already finished
    }
};

return await new CliApp(services).RunAsync(args, interrupt.Token);
