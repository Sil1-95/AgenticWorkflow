# Claude Code

This page covers what is specific to a role bound to a `claude-code` profile. The workflow itself is in [concepts.md](concepts.md), and the settings in
[configuration.md](configuration.md).

**Supported and tested: Claude Code 2.1.332.** Another version works only if it still offers the options AgenticWorkflow passes (`--model`, `--effort`, `--session-id`, `--resume`,
`--permission-mode`, `--allowedTools`, `--disallowedTools`, `--settings`); a profile that sets a model or reasoning is refused rather than guessed when Claude Code cannot be asked.

## Profiles

```json
"profiles": {
  "claude-main":   { "harness": "claude-code", "model": "opus",   "reasoning": "high" },
  "claude-review": { "harness": "claude-code", "model": "sonnet", "reasoning": "low" },
  "claude-default": { "harness": "claude-code" }
}
```

* `model` is passed as `--model <model>`: an alias such as `opus` or `sonnet`, or a full model name. Omitted means Claude Code's own setting.
* `reasoning` is passed as `--effort <level>`. The level must be one the installed `claude --help` lists (for example `low`, `medium`, `high`, `xhigh`, `max`); the list is read from the
  installed program, never assumed, so a level your version does not offer is refused with the levels it does offer. Omitted means Claude Code's own setting.
* `claude-default` sets neither, which is a complete profile: Claude Code runs with its own model and effort level.
* The permission mode, the allow and deny rules and the evidence hooks never depend on the profile.

A recorded model and reasoning are the **main native session configuration AgenticWorkflow requested**. They do not guarantee that Claude Code's own internal helper requests use only that
model.

## Models

The models offered for a Claude Code profile come from the installed program. `aw harnesses` starts it headless, with customizations and tools off and no session saved, and reads the model
list its start-up handshake reports. No prompt is sent, so no model is called. If it gives no list, only the names `claude --help` mentions are offered. Neither is a statement of everything
your account can use: a name you type is passed on as written, and Claude Code decides at launch.

## Conversations and resume

Each task's conversation id is a UUID AgenticWorkflow generates and passes with `--session-id`. Every continuation (approve, answer, request changes, recovery) relaunches Claude Code with
`--resume <uuid>`, which re-enters the **same** conversation. Only canonical UUIDs are ever passed (Claude Code treats anything else as a search term and opens a picker). A conversation Claude
Code reports as missing is a recoverable failure, never a silent fresh start.

## Workflow signals and evidence

The workflow's typed signals reach Claude Code as an MCP server and its tool use is observed through hooks, both supplied per session through `--settings` with a settings file AgenticWorkflow
writes for that session only. The evidence hooks are observational (the only hook that refuses anything is the [tool guard](#the-tool-guard)): they record what Claude Code ran, through
the evidence host (`AgenticWorkflow.ClaudeEvidenceHook.exe`, shipped beside `aw.exe`). This record is what lets the agent's own run of a check
[count as evidence](concepts.md#verification-and-evidence). How records are attributed to a task is in [architecture.md](architecture.md#common-signal-semantics-harness-specific-attribution).

The same server gives every role `read_task_context`, the read-only [task context](architecture.md#the-durable-task-context) of the session's own task: what the task means and the
current work. Nothing is sent to a session that cannot have it. It is allowed in that session's
settings, and no hook records its use.

## The tool guard

Every session's settings file also installs AgenticWorkflow's `PreToolUse` hook. It runs before each shell tool (`Bash`, `PowerShell`, `Monitor`) and, for a Primary and for the Worker of a
task with a [WHAT or HOW stage](concepts.md#the-what-as-project-files), before every tool. It only ever refuses; otherwise it says nothing and the ordinary permission rules apply. A refusal comes before any permission prompt, so approving a prompt cannot
get past it. It refuses:

* in every session, AgenticWorkflow's own command line, `aw`;
* in every session, the other [commands no agent session runs](configuration.md#commands-no-agent-session-runs), with a message that says the operation is not allowed;
* in every session, [every Git command outside the supported inspection forms](configuration.md#git-in-agent-sessions);
* while a [required Proof Contract is missing](concepts.md#proof-contract-first), every tool except reading, searching, the workflow's own tools, recognised harmless commands and file writes the
  next rule permits;
* a file tool writing what the turn's [write authority](architecture.md#write-authority-and-specification-artifacts) does not permit: before implementation is permitted, everything (on a
  task with a WHAT or HOW stage, everything but its change files), and during it the [controller-owned specification files](concepts.md#who-writes-which-files).

It recognises a refused command named plainly or by a path, and handed on in the ordinary ways: `cmd /c …`, `powershell` or `pwsh -Command "…"`, `bash -c "…"`, `Start-Process`, `&`,
`Invoke-Expression`, `dotnet aw.dll` and the like, including after `sudo`, `env`, `timeout` and similar words.

A session whose hooks do not run is not used. AgenticWorkflow waits up to 30 seconds after the launch for its session start hook; if it has not run (hooks disabled by a setting or a managed policy,
for example), the session is ended before anything is sent to it and the reason is reported. A call the guard cannot read is refused, and the hook is declared with a 60 second timeout and
`onFailure: block`, so Claude Code (2.1.295 or later) also blocks a tool whose guard fails to answer.

**Limits.** The guard is not a shell interpreter. A command assembled from variables or encoded is not recognised, and neither is `aw` called by a script or by a program the session
may run, such as a test. AgenticWorkflow also cannot prove that no later hook invocation ever fails unnoticed: that depends on Claude Code running the hook and honouring its answer. The
controller's workspace check after every locked turn does not depend on hooks and always runs.

## Permissions, trust and native prompts

The session starts in `acceptEdits` mode: reading and editing inside the working directory need no prompt, and so do the commands the toolchain and `allowCommands` list plus
[supported Git inspection](configuration.md#git-in-agent-sessions) in the Bash and PowerShell tools. Every other Git command is refused by the tool guard, so it never becomes a native prompt.

The [commands no agent session runs](configuration.md#commands-no-agent-session-runs), `aw` among them, and the `WebFetch` and `WebSearch` tools are always denied, in every role, and a
project cannot allow them again. A deny rule wins over every allow rule. An agent asks and reports through the workflow's typed signals; accepting, approving, answering, binding, aborting
and configuring are yours. Two layers refuse the commands:

1. Claude Code's own deny rules for the Bash and PowerShell tools (what a toolchain refuses besides, as `Bash` rules only).
2. The [tool guard](#the-tool-guard), which also reads the wrapped forms.

Neither filters the network, and both have [limits](#the-tool-guard). If an unrecognised form of a refused command reaches you as a native prompt, do not approve it. Approving a native
prompt is never a workflow decision.

Anything else that needs permission is a **native prompt**: Claude Code asks it in its own session and a person answers it there. The same holds for "trust this folder" and a login.
Claude Code reports such a wait to Herdr as *blocked*, so the cockpit shows it as a native prompt, distinct from a workflow gate, and takes you to the agent's terminal, where you
answer it ([herdr.md](herdr.md#native-prompts)). AgenticWorkflow never answers, allows or denies it, and no permission-bypass flag is ever used. Open the repository in Claude Code once
and trust it yourself before the first task.

## Reviewer, prover and delegating Primary sessions

A reviewer or prover is a **fresh** Claude Code session with its own profile. Every file-editing tool (`Edit`, `Write`, `MultiEdit`, `NotebookEdit`) is denied, and the permission mode is
`default` instead of `acceptEdits`. It may run commands: the toolchain, `allowCommands` and supported Git inspection need no prompt, any other command is a [native
prompt](#permissions-trust-and-native-prompts), and the [tool guard](#the-tool-guard) refuses what no session runs. Nothing predicts what a command changes, so the controller
[compares the workspace](concepts.md) after the session: any observed modification blocks the task.

The Primary of a `delegate_execution` task runs under the same permissions until the task has a [WHAT or HOW stage](concepts.md#the-what-as-project-files). From then on it writes its change's
files, so it has an ordinary session's permissions: the [tool guard](#the-tool-guard) refuses its file tools anything else, and the workspace comparison blocks the task if anything else
changed, a shell command's writes included.

In a prover's session each command's result is followed by the [evidence reference](concepts.md#what-a-proof-cites) it was recorded under, added by the session's own `PostToolUse` and
`PostToolUseFailure` hooks as context, and AgenticWorkflow's `observe_file` tool is allowed so that files can be cited.

## Global configuration

AgenticWorkflow does not read for writing, create or modify Claude Code's global or user settings, or the project's `.claude` files. Everything it adds is session-local: command-line
options and the per-session settings file. Uninstalling leaves Claude Code exactly as it was.
