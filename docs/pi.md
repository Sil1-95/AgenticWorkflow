# Pi

This page covers what is specific to a role bound to a `pi` profile. The workflow itself is in [concepts.md](concepts.md), and the settings in [configuration.md](configuration.md).

**Tested with Pi 1.8.0** (`@earendil-works/pi-coding-agent`); no other version is claimed. Another version, earlier or later, works only if it still offers every option listed under [Options used](#options-used); otherwise the
profile is refused with `unsupported_configuration`.

## Profiles: model and reasoning

```json
"profiles": {
  "pi-main":   { "harness": "pi", "model": "provider/model-id", "reasoning": "high" },
  "pi-native": { "harness": "pi" }
}
```

`provider/model-id` is a placeholder: use an exact entry from Pi's own model list (`pi --offline --list-models`). `pi-native` sets neither, so Pi uses its own configured model and thinking
level.

* `model` is the value Pi takes for `--model`: **`<provider>/<id>`**. There is no separate provider field. Omitted means Pi's own setting.
* `reasoning` is a Pi thinking level (`off`, `minimal`, `low`, `medium`, `high`, `xhigh`, `max`, as the installed Pi lists them). A model that does not support reasoning allows only `off`.
  Omitted means Pi's own setting.

Pi itself only warns about an unknown model or level and silently substitutes or clamps it. AgenticWorkflow therefore **validates first** (the model must be listed by `pi --offline
--list-models`, the level by `pi --help`) and **verifies after launch** (Pi reports the model and level it started with; a mismatch stops the session). A value is honoured or refused, never
replaced. If Pi cannot be found or asked, or lists no model, every Pi profile is refused, one that sets neither included: configure a provider or log in with Pi, then try again.

## Launch and resume

On Windows `pi.cmd` is never launched (a command shell would reinterpret arguments). AgenticWorkflow reads it and starts the script it names with `node.exe` and an argument list:

* **npm installation:** the bundled `cli.js`.
* **Pi's managed Windows installer:** the `pi-launcher.js` beside `pi.cmd`. The shim must be unmodified: `@ECHO off` and `node "%~dp0pi-launcher.js" %*`, nothing else.

Any other shim, a missing script, or a `node` that is itself a `.cmd` or `.bat` is not launched, and `aw doctor` says why. `pi.ps1` is not used.

A reviewer or prover is launched with `--tools read,grep,find,ls,bash,mcp__aw__*`: it may run commands and has no tool that writes a file. The Primary of a `delegate_execution` task is
launched read-only, with `--tools read,grep,find,ls,mcp__aw__*`. Once that task has a
[WHAT or HOW stage](concepts.md#the-what-as-project-files), its Primary gets `--tools read,grep,find,ls,write,edit,mcp__aw__*` instead, because it writes its change's files; the [tool guard](#the-tool-guard)
refuses it every other file. `mcp__aw__*` keeps [AgenticWorkflow's own tools](#workflow-signals) available to these sessions; the tools of any other MCP server are not. The controller also compares
the workspace: any observed modification that is not permitted blocks the task.

Each task's conversation id is a UUID AgenticWorkflow generates and passes with `--session-id`. Every continuation (approve, answer, request changes, recovery) relaunches Pi with
`--session <uuid>`, which re-enters the **same** conversation. A malformed reference is refused before anything starts, and a conversation Pi reports as missing is a recoverable failure, never a
silent fresh start.

## Workflow signals

Pi reaches the workflow's typed signals through a per-session **extension** loaded with `-e`; nothing global is written and Pi's own configuration is never modified. The extension exposes the
same MCP server Claude uses, records Pi's own model and thinking level at start for the controller to check, and reports each successful signal together with **Pi's own session id**
([attribution](architecture.md#common-signal-semantics-harness-specific-attribution)).

The extension also reports the shell commands a **reviewer or prover** ran. In a prover's session each command's result ends with the
[evidence reference](concepts.md#what-a-proof-cites) it was recorded under: the extension appends it to the result Pi shows the model, and changes nothing else. Pi's own `read` tool
gives nothing to cite; the prover observes a file it wants to cite with AgenticWorkflow's `observe_file`. No other Pi session's tool executions are observed (unlike Claude's), so the
controller runs **every** configured check itself for a Pi session.

The same server gives every role `read_task_context`, the read-only [task context](architecture.md#the-durable-task-context) of the session's own task: what the task means and the
current work. Nothing is sent to a session that cannot have it.

## The tool guard

The extension asks the same [guard Claude Code's hook uses](claude-code.md#the-tool-guard) before every shell command (`bash`, and `powershell` where Pi's settings enable it) of every session and, while the controller narrows what a session may
write (before implementation is permitted, for a Primary that must delegate, for [controller-owned specification files](concepts.md#who-writes-which-files), or while a
[required Proof Contract is missing](concepts.md#proof-contract-first)), before every tool call. It blocks whatever the guard refuses.

At launch the extension runs the guard once and reports the result; a session whose extension did not report, or could not reach the guard, is not used. If the guard cannot be run later, every call
it would have been asked about is blocked. The controller's workspace check after a locked turn runs independently of all of this.

## Permissions, trust and native prompts

Pi 1.8.0 has no native tool-permission prompts, and AgenticWorkflow auto-approves nothing. Pi can still ask a person something:

* **Project trust.** Shown only when the project has protected `.pi` resources and Pi's `defaultProjectTrust` is `ask`. The setting belongs to you; AgenticWorkflow does not change it. This
  prompt emits **no Herdr status**, so it cannot be identified. When someone is attending and Pi has not reported ready after the startup budget, the cockpit says Pi *may* be waiting for you,
  keeps the session, and the task continues when Pi becomes ready. Go to the agent's terminal ([herdr.md](herdr.md#native-prompts)) and answer it there. Unattended, the start fails with a reason.
* **Extension dialogs** raised mid-task are visible and actionable in the agent's session, and are shown as "waiting for input" only if Pi reports them.

## Limitations

* **Command refusal is best-effort.** For Pi the [tool guard](#the-tool-guard) is the only thing that refuses a command, and it is
  [not a sandbox](configuration.md#commands-no-agent-session-runs). Pi asks no permission for a command, so whatever is not refused runs, and `allowCommands` restricts nothing there.
* A **Pi reviewer or prover runs commands with `bash`, and is asked about none of them.** Its PowerShell tool is not offered. A command that changes the project is not stopped: the workspace
  comparison after the session [blocks the task](concepts.md).
* A **Pi Primary of a `delegate_execution` task cannot run commands.** Pi has no per-command read-only shell, so besides AgenticWorkflow's own tools it gets file tools only: reading ones,
  and, on a task with a WHAT or HOW stage, writing ones the guard holds to its specification files.
* A Pi **trust prompt has no status**; it can only be flagged after a quiet period, not identified.
* A prompt Herdr pasted but Pi never started is detected: after 60 seconds idle with no turn the attempt is reported failed ("the prompt was not taken"), nothing is
  typed again, and the task is blocked and recoverable.
* Only Pi sessions AgenticWorkflow created, or can identify by their recorded id, are managed.

## Options used

`--model`, `--thinking`, `--session`, `--session-id`, `-e/--extension`, `--tools`, `--offline --list-models`, and the extension API (`registerMcpServer`, `session_start`, `tool_call`,
`tool_result`, `turn_end`, `ctx.sessionManager.getSessionId`, `ctx.abort`). If an option is missing, the profile is refused.
