using System.Text.Json;
using AgenticWorkflow.Cli.Reporting;
using AgenticWorkflow.Cli.Runtime;

namespace AgenticWorkflow.Cli.Commands;

/// <summary>
/// <c>aw harnesses</c>: what each supported harness installed here offers to choose (availability, models, reasoning levels), as one JSON document. It asks the programs themselves for
/// their help and model list; it starts no agent, calls no model and writes nothing.
/// </summary>
internal sealed class HarnessesCommand(CliServices services)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = false };

    public int Execute()
    {
        services.Out.Write(JsonSerializer.Serialize(new Report(services.RuntimeFactory.DescribeHarnesses()), Json) + "\n");

        return ExitCodes.Success;
    }

    private sealed record Report(IReadOnlyList<HarnessCapabilities> Harnesses);
}
