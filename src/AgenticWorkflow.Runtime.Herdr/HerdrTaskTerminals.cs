using System.Text.RegularExpressions;

namespace AgenticWorkflow.Runtime.Herdr;

/// <summary>
/// The terminals a runtime started in a task tab of the person's app, identified after the fact. The core is the person's, shared with everything else they run, so a terminal is
/// only ever listed or ended when it carries the runtime's own marker, and the core itself is never started or stopped.
/// </summary>
public static partial class HerdrTaskTerminals
{
    private const string Prefix = "herdr:";
    private const string RuntimeLabel = "aw_runtime";

    /// <summary>The durable name of what a runtime with <paramref name="marker"/> may leave behind on the core <paramref name="session"/>.</summary>
    public static string OwnedName(string marker, string session) => $"{Prefix}{marker}@{session}";

    public static bool IsOwnedName(string? name) => name is not null && Owned().IsMatch(name);

    /// <summary>
    /// The live agent terminals of a task on the core <paramref name="session"/>, whichever runtime started them, oldest first: those that carry both a runtime's marker and the
    /// task's id. Read-only; empty when the core is gone or has none.
    /// </summary>
    public static async Task<IReadOnlyList<NativeSessionInfo>> FindAsync(string session, string task, string executable, TimeSpan commandTimeout, CancellationToken cancellationToken)
    {
        var client = Client(session, executable, commandTimeout);

        try
        {
            // Asked first, because listing the terminals of a core that is not running would start it.
            await client.GetServerStatusAsync(cancellationToken).ConfigureAwait(false);

            var terminals = await ListAsync(client, TaskTabPlacement.TaskLabel, task, cancellationToken).ConfigureAwait(false);

            return
            [
                .. terminals
                    .Where(terminal => terminal.Labels.ContainsKey(RuntimeLabel))
                    .Select(terminal => new NativeSessionInfo(session, terminal.Address, terminal.Status?.State, terminal.Status?.Message, terminal.Name)),
            ];
        }
        catch (HerdrException)
        {
            return [];
        }
    }

    /// <summary>
    /// Ends the named runtime's terminals whose agent is not at rest (a dead controller's turn must not carry on beside the next one) and says whether that is confirmed: true when
    /// none of them is working any more or the core is not running, false when it cannot be asked. Agents at rest stay visible.
    /// </summary>
    public static async Task<bool> StopBusyAsync(string name, string executable, TimeSpan commandTimeout, CancellationToken cancellationToken)
    {
        var (marker, session) = Parse(name);
        var client = Client(session, executable, commandTimeout);

        try
        {
            await client.GetServerStatusAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (HerdrCommandException e) when (e.Kind == "unavailable")
        {
            return true;
        }
        catch (HerdrException)
        {
            return false;
        }

        try
        {
            foreach (var terminal in (await ListAsync(client, RuntimeLabel, marker, cancellationToken).ConfigureAwait(false)).Where(t => !TaskTabPlacement.IsAtRest(t)))
            {
                await IgnoringAsync(() => client.KillAsync(terminal.Address, cancellationToken), "not_found", "finished").ConfigureAwait(false);
                await IgnoringAsync(() => client.RemoveAsync(terminal.Address, cancellationToken), "not_found").ConfigureAwait(false);
            }

            return (await ListAsync(client, RuntimeLabel, marker, cancellationToken).ConfigureAwait(false)).All(TaskTabPlacement.IsAtRest);
        }
        catch (HerdrException)
        {
            return false;
        }
    }

    /// <summary>Ends one terminal over a connection to its core; a terminal that is already gone is not a failure.</summary>
    internal static async Task EndAsync(HerdrCall core, string terminal, CancellationToken cancellationToken)
    {
        await IgnoringAsync(() => core("terminal.kill", new { terminal }, cancellationToken), "not_found", "finished").ConfigureAwait(false);
        await IgnoringAsync(() => core("terminal.rm", new { terminal }, cancellationToken), "not_found").ConfigureAwait(false);
    }

    private static HcClient Client(string session, string executable, TimeSpan commandTimeout)
        => new(new HcClientOptions { Executable = executable, Session = session, CommandTimeout = commandTimeout });

    /// <summary>The live terminals that carry the label <paramref name="label"/> with <paramref name="value"/>.</summary>
    private static async Task<IReadOnlyList<HerdrTerminal>> ListAsync(HcClient client, string label, string value, CancellationToken cancellationToken)
    {
        var listed = await client.ListAsync(includeFinished: false, new Dictionary<string, string> { [label] = value }, cancellationToken).ConfigureAwait(false);
        var terminals = new List<HerdrTerminal>();

        // The listing is a summary, so each terminal is asked for its full description; the label is checked again on that answer before the terminal counts.
        foreach (var summary in listed.Where(t => t.IsLive))
        {
            var terminal = await client.GetAsync(summary.Address, cancellationToken).ConfigureAwait(false);

            if (terminal.IsLive && terminal.Labels.GetValueOrDefault(label) == value)
                terminals.Add(terminal);
        }

        return terminals;
    }

    private static async Task IgnoringAsync(Func<Task> call, params string[] kinds)
    {
        try
        {
            await call().ConfigureAwait(false);
        }
        catch (HerdrCommandException e) when (e.Kind is not null && kinds.Contains(e.Kind))
        {
            // expected: the terminal is already gone
        }
    }

    private static (string Marker, string Session) Parse(string name)
        => Owned().Match(name) is { Success: true } match
            ? (match.Groups[1].Value, match.Groups[2].Value)
            : throw new ArgumentException("Not the name of a runtime's task terminals.", nameof(name));

    [GeneratedRegex(@"^herdr:([0-9a-f]{8})@([A-Za-z0-9][A-Za-z0-9._-]{0,63})\z", RegexOptions.CultureInvariant)]
    private static partial Regex Owned();
}
