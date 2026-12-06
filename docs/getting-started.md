# Getting started

This is the practical path from a downloaded release to a first task. For the ideas behind it, see [concepts.md](concepts.md); you do not need them to start. The supported platform is
Windows x64 (tested on Windows 11). To build from source instead, see [CONTRIBUTING.md](../CONTRIBUTING.md).

## 1. Prerequisites

| Need | Notes |
|---|---|
| Windows x64 | Tested on Windows 11. |
| Git | The workspace must be a Git repository root. AgenticWorkflow reads Git state and never commits, pushes or changes history. |
| Herdr app and `hc` on `PATH` | Hosts the agents. The cockpit is a Herdr app mod. |
| An agent harness | Claude Code (`claude` on `PATH`), [Pi](pi.md) (`pi` on `PATH`), or both. |

You do **not** need the .NET SDK or runtime, Node.js, or a clone of this repository: the release is self-contained.

Versions this release was tested with: Herdr `hc` 0.1.22, Claude Code 2.1.332, Pi 1.8.0.

Open the target repository once in the harness and trust it yourself. AgenticWorkflow never accepts a trust prompt for you; if a harness asks while starting, you answer it in the agent's own
session (step 8).

## 2. Install

1. Download `AgenticWorkflow-<version>-win-x64.zip` and extract it anywhere (for example your Downloads folder).
2. In PowerShell, from the extracted folder:

   ```powershell
   .\install.ps1
   ```

3. Open a **new** terminal (a terminal that was already open keeps its old `PATH`) and check the installation:

   ```powershell
   aw --version
   aw doctor
   ```

If Windows refuses to run the script (*running scripts is disabled*, or a warning about a downloaded file), do either of these once, then run `.\install.ps1` again:

```powershell
Get-ChildItem -Recurse . | Unblock-File                                    # mark the extracted files as trusted
powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1           # or: run this one script with a one-time policy override
```

`install.ps1` checks the release against its manifest, stops an idle AgenticWorkflow controller (and refuses, changing nothing, if one is supervising running tasks), then reports exactly what it
installed and where:

| What | Where |
|---|---|
| Application (`aw`, the evidence hook, the runtime) | `%LOCALAPPDATA%\Programs\AgenticWorkflow\bin`, which is added to your user `PATH` |
| Run history and controller state | `%LOCALAPPDATA%\AgenticWorkflow` (never touched by install, update or a normal uninstall) |
| Herdr cockpit | `<Herdr home>\mods\agenticworkflow`, a copy, with its settings in `<Herdr home>\agenticworkflow`. Herdr home is `%HERDR_APP_HOME%` if set, otherwise `~\.config\herdr-app`. |

Options: `-InstallDir`, `-HerdrHome`, `-NoPath` (leave `PATH` alone), `-NoCockpit`, `-AllowDowngrade`.

**`aw doctor`** prints one line per check: `PASS`, `WARN` (an optional thing is missing or unusual) or `FAIL` (normal operation is not possible), with what to do about it. It checks the
installation, the state folder, the controller, Git, Herdr, Claude Code and Pi (you need at least one), the cockpit, and, inside a project, its profiles. It starts no agent and makes no model
call. Exit code 33 means a check failed.

### Update

Extract the newer release and run its `install.ps1`. Your run history and project configuration are kept; the application and the cockpit are replaced and no file of the old version is left
behind. An installed release is never silently replaced by an older one (`-AllowDowngrade` overrides that deliberately).

### Uninstall

```powershell
& "$env:LOCALAPPDATA\Programs\AgenticWorkflow\uninstall.ps1"
```

This removes the application, the `PATH` entry and the cockpit, and nothing else; other Herdr mods and settings are never touched. Your run history stays in
`%LOCALAPPDATA%\AgenticWorkflow`. `-PurgeState` deletes it too, after an explicit confirmation, and cannot be undone.

## 3. Open the cockpit

Open Herdr (with a space open), press **Ctrl+Shift+P** and run **Open AgenticWorkflow**. Details and troubleshooting: [herdr.md](herdr.md).

## 4. Initialize a project

Open the cockpit in the project's Herdr space: it takes the project from the space ([herdr.md](herdr.md#the-project-and-its-tasks)), and if the project has no
configuration offers **Set up AgenticWorkflow**. Setup writes `.aw\agenticworkflow.json` from choices you confirm: profiles, the default execution strategy and role profiles, toolchain, the
verification checks, the writable and protected paths, and whether a final human ACCEPT is required. Nothing is guessed on your behalf, and setup never overwrites an existing file. Change it
later with **Edit project configuration** ([herdr.md](herdr.md#set-up-or-edit-a-projects-configuration)). The form proposes one profile to start from, `claude-default` (Claude Code
with its own model and reasoning), selected for the Primary: keep it, change it or replace it. It is saved in the file like any other.

The toolchain is `dotnet`, `flutter` or `custom`. Use `custom` for any other environment (for example a Unity project): no build or test command is assumed, so the checks you enter are the
whole verification ([configuration.md](configuration.md#toolchains)). If there is nothing to run yet, enter none and ACCEPT results yourself
([no predefined checks](configuration.md#no-predefined-checks)).

Prefer files? Copy [`examples/agenticworkflow.json`](../examples/agenticworkflow.json) to `.aw\agenticworkflow.json` in the repository and edit it; commit it with the project.
[configuration.md](configuration.md) describes every setting.

These are defaults: each task records the settings it starts with. Tasks and the text you give them are [stored on your computer](configuration.md#what-is-stored-locally), so keep secrets out
of them.

**Trust the project's commands.** Reading the configuration runs nothing. Its verification checks, and the commands it lets agents run without asking, take effect only once you have
reviewed and trusted them on this machine, and until then no task starts. Use **Review and trust configured commands** in the cockpit, or `aw project trust-commands` in a terminal. A change
to those commands needs a new review ([configuration.md](configuration.md#trusting-a-projects-commands)).

```powershell
aw show --workspace <repo>                     # validates the configuration and prerequisites; starts nothing
aw project inspect --workspace <repo>
aw project trust-commands --workspace <repo>   # shows the commands and asks you to type 'yes'
```

## 5. Create profiles

A profile names a harness and, optionally, a model and a reasoning level; a role is bound to a profile explicitly. Only the profiles defined under `profiles` exist (the cockpit's project
configuration form writes them for you):

```json
"profiles": {
  "claude-main": { "harness": "claude-code", "model": "opus", "reasoning": "high" },
  "pi-main":     { "harness": "pi", "model": "provider/model-id", "reasoning": "high" }
}
```

`roles` selects a default profile for each role: `primary` (required), `worker`, `reviewer` and `prover`. The Primary receives the task and normally does the work; a Worker starts only if
execution is delegated to it, so selecting one costs nothing until then. Whether delegation is allowed, forbidden or required is the project's `executionStrategy`
([concepts.md](concepts.md#execution-strategy)); to have a strong model direct and a smaller or local one always implement, select both and set `delegate_execution`.

`provider/model-id` is a placeholder: use an exact entry from `pi --offline --list-models`. Leaving `model` or `reasoning` out means the harness's own setting, and the cockpit says so
(`native default`). See [configuration.md](configuration.md#profiles-and-role-bindings), [claude-code.md](claude-code.md) and [pi.md](pi.md).

## 6. Start a task

In the cockpit, **New task**: check the project, describe the objective, and check the **Execution strategy** and the profiles of the **Primary**, **Worker**, **Reviewer** and **Prover**. The
project's defaults are preselected; what you change applies to this task only. Only the Primary is sure to run: the others start when the task has a job for them
([herdr.md](herdr.md#new-task)). The task's agents work in a tab of the space, where you can watch them.

From a terminal the equivalent is `aw run "<objective>"` (see [cli.md](cli.md)).

## 7. Respond to workflow gates

When the workflow needs you, the task shows a **gate** in the cockpit. Read what is proposed, then decide:

| Gate | You can |
|---|---|
| CLARIFY (the agent asked a question) | answer |
| WHAT / HOW (a proposed requirement or technical design) | approve, request changes, abort |
| ACCEPT (the result awaits your decision) | accept, request changes, abort |

An approval applies to exactly what you were shown; if the proposal changed meanwhile, the cockpit refuses the decision and refreshes. Typed text is never an approval.

A **WHAT** is written as [files in your project](concepts.md#the-what-as-project-files), under `openspec/`. The card shows the decisions you are asked to take and the files your approval
binds: read them (in your editor, with **Read the specification files**, or with `aw spec show <run-id> --all`) before approving. If they change afterwards, the approval no longer holds and
you are asked again, and nothing that rests on it can be approved or accepted meanwhile. A task with neither a WHAT nor a HOW stage creates no such files and observes nothing under `openspec/`.

A **HOW** is the [technical design](concepts.md#the-how-as-project-files), written per capability to the change's `specs/<capability>/design.md`. It needs no WHAT; where the task has both, you decide the WHAT first. Its
card works the same way: read the decisions, the files (**Read the design files**) and then approve or send it back.

A task with an approved WHAT or HOW always ends at **ACCEPT**, whatever the project's setting: accepting is what makes the change
[current truth](concepts.md#finalization-what-accept-does-to-the-specifications), and the card shows what it will create, replace and archive.

## 8. Answer the agent's own prompts

Claude Code or Pi may itself need you: a permission, a "trust this folder", a login. That is a **native prompt**, not a workflow gate. The task card shows it, and **Go to agent** takes you to the
agent's pane, where you answer it. AgenticWorkflow never answers it for you. The run continues when the agent does.

If something fails, the task shows why and offers only the recovery actions that are legal (Resume workflow, choose or change a role's profile, or Abort); see
[herdr.md](herdr.md#recovery).

## Troubleshooting

| Symptom | Check |
|---|---|
| Anything unexpected | Run `aw doctor`: it names what is wrong and what to do. |
| `aw` is not found in a terminal | Open a new terminal (an open one keeps its old `PATH`), or re-run `install.ps1`. |
| Cockpit says it cannot find `aw`, or reports a different version | Re-run `install.ps1` from the release you want. |
| No "Open AgenticWorkflow" in the palette | Open a space in Herdr first, and check `aw doctor` reports the cockpit as installed. |
| Cockpit says the controller cannot start | Run `aw ctl health` in a terminal to see the reason. |
| `aw show` reports the project is not ready | It lists every problem in the configuration or prerequisites. |
| A task is refused because the project's commands are not trusted | Review and trust them (step 4). A change to the checks or to the commands agents may run needs a new review. |
| `install.ps1` refuses to continue | Something is still supervising tasks, or a program is using the installed files. Its message says which; finish or abort the tasks (`aw abort <run-id>`), close terminals running `aw`, and run it again. |
