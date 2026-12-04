# Configuration

Project configuration supplies defaults for task creation. A started task uses its [recorded settings](#defaults-and-started-tasks) and does not inherit later changes.

A project is configured by one file, `.aw\agenticworkflow.json` in the repository. It is strict, versioned JSON: no comments, no trailing commas, unknown or duplicate members are errors, every
problem is reported at once, and nothing is launched until the file is valid. AgenticWorkflow never guesses a toolchain, profile or check.

Reading the file runs nothing: its commands take effect only once you have [trusted them locally](#trusting-a-projects-commands).

Create it from the cockpit (**Set up AgenticWorkflow**), with `aw project init`, or by copying [`examples/agenticworkflow.json`](../examples/agenticworkflow.json) to
`.aw\agenticworkflow.json`. Change it from the cockpit, with [`aw project update`](#editing-the-configuration), or in your own editor. Validate it with `aw show` (it starts nothing and writes
nothing). Harness-specific details are in [claude-code.md](claude-code.md) and [pi.md](pi.md).

## Where it is

A project is set up when `.aw\agenticworkflow.json` exists in its workspace. No other file is read as its configuration, and no command takes one.

`.aw` is the folder reserved for files AgenticWorkflow keeps inside a project. The configuration is the only one; tasks and their history are stored
[outside the repository](#what-is-stored-locally). The folder is meant to be committed with the project, so do not add it to `.gitignore`.

## Example

```json
{
  "version": 2,
  "roles": {
    "primary": "claude-main",
    "worker": "pi-main",
    "reviewer": "claude-review",
    "prover": "claude-review"
  },
  "executionStrategy": "adaptive",
  "profiles": {
    "claude-main":   { "harness": "claude-code", "model": "opus",   "reasoning": "high" },
    "pi-main":       { "harness": "pi", "description": "Pi's own model and thinking level" },
    "claude-review": { "harness": "claude-code", "model": "sonnet", "reasoning": "low" }
  },
  "toolchain": "dotnet",
  "acceptance": "human",
  "maxTurns": 3,
  "verification": [
    { "id": "build", "executable": "dotnet", "arguments": ["build", "--nologo"], "timeoutSeconds": 600 },
    { "id": "tests", "executable": "dotnet", "arguments": ["test", "--nologo", "--no-build"], "timeoutSeconds": 900 }
  ],
  "scope": {
    "writable": ["src/**", "tests/**"],
    "protected": [".git/**", "Directory.Build.props", "global.json", "AGENTS.md"]
  },
  "allowCommands": [],
  "operatingNotes": "Follow the existing code style. Do not add dependencies."
}
```

## Settings

| Member | Required | Meaning |
|---|---|---|
| `version` | yes | `2`. A file with any other value is refused. |
| `roles` | yes | The default profile of each [role](concepts.md#roles-profiles-and-bindings): `primary` (required), and optionally `worker`, `reviewer` and `prover`. A selection starts no session; without one the role is unbound (see below). |
| `executionStrategy` | no | `adaptive` (default), `primary_only` or `delegate_execution`: the project's default [execution strategy](concepts.md#execution-strategy). Override per task with `--execution`; the value is stored with the task when it starts. |
| `profiles` | yes | The [profile definitions](#profiles-and-role-bindings): at least the Primary's, and every other profile a role names. |
| `toolchain` | yes | `dotnet`, `flutter` or `custom`. Chosen explicitly, never detected; any other value is an error. See [Toolchains](#toolchains). |
| `acceptance` | no | `none` (default): the controller completes verified work itself, except a task with an approved WHAT or HOW, which [always needs your ACCEPT](concepts.md#finalization-what-accept-does-to-the-specifications). `human`: the task waits at an ACCEPT gate. Override per task with `--acceptance` or the cockpit's *ACCEPT* choice; the value is stored with the task when it starts. Without any verification check only `human` is accepted. |
| `maxTurns` | no | 1–20, default 3. The initial turn plus repair turns after a failed verification. Delegating uses none of them the first time within a semantic revision. |
| `verification` | yes | The controller-run checks (below). At least one, except in a `custom` project with `acceptance: human`, which may start with `[]` ([no predefined checks](#no-predefined-checks)). |
| `scope.writable` | yes | Paths the task's work may change: `dir/**`, a file, or `**` for everywhere not protected. The files of a task's own [WHAT](concepts.md#the-what-as-project-files) need not be listed. |
| `scope.protected` | no | Paths that must not change. Protected wins over writable. A change to one, like a change outside the writable paths, [fails verification](concepts.md#verification-and-evidence). [AgenticWorkflow's own files](#agenticworkflows-own-files-are-protected) are always protected and need not be listed. |
| `allowCommands` | no | Extra narrow command prefixes the agent may run without asking, e.g. `dart format`. Git, `aw` itself, shells and other command launchers, and wildcards are rejected, and no entry allows a [command no agent session runs](#commands-no-agent-session-runs). |
| `operatingNotes` | no | Extra project guidance appended to the toolchain's defaults, if it has any (at most 4000 characters). |

The completion boundary is always the working tree. Completion needs passing controller checks of its final state or, where no check is defined, your ACCEPT.

### Toolchains

A toolchain is a small preset for what the agent may run without asking and a line of operating guidance. It never selects a profile, and it grants nothing that
[no agent session runs](#commands-no-agent-session-runs).

| `toolchain` | Commands the agent may run without asking | Operating notes |
|---|---|---|
| `dotnet` | `dotnet build`, `dotnet test`, read-only Git | how to run them (one plain command per call) |
| `flutter` | `flutter analyze`, `flutter test`, read-only Git; `flutter pub` and `dart pub` denied | how to run them |
| `custom` | read-only Git only | only the general note on how pre-approval works |

`custom` is for any environment without a built-in preset (a game engine such as Unity, a polyglot repository, an unusual build system). It adds **no** build or test command and guesses
none: what is verified is exactly the `verification` you list, what the agent may run is exactly `allowCommands`, and project guidance is exactly `operatingNotes`. Every scope, security and
verification rule applies as for any toolchain. For example:

```json
"toolchain": "custom",
"verification": [
  { "id": "tests", "executable": "make", "arguments": ["verify"], "timeoutSeconds": 1800 }
],
"allowCommands": ["make verify"],
"operatingNotes": "Run `make verify` once per turn. Do not edit anything under Library/."
```

Replace `make verify` with whatever command proves your project is right, for example the command line that runs your engine's tests. When there is nothing to run yet, list none (below)
rather than a command that proves nothing.

### Verification checks

Each check is `id`, `executable`, `arguments` (a list), optional `timeoutSeconds` (1–7200, default 600) and `description`. Checks are started directly with an argument list; there is no shell, so
`&&`, pipes and redirection do not exist; `aw project init` and the cockpit also refuse a command interpreter (`bash`, `sh`, `cmd`, `powershell`, `pwsh`, `wsl`, `env`, `xargs`, `sudo`, `start`, …) as a check. The ids
`workspace_scope` and `workspace_stable` are reserved for the controller's own sensors. On Windows a `.cmd`/`.bat` toolchain script is supported, but its arguments may not contain `& | < > ^ % ! "`
(they are refused, not escaped). Checks run only once you have [trusted them](#trusting-a-projects-commands).

How the program is found depends on how the check names it:

* A relative path with a folder (`tools\check.cmd`) is resolved against the folder the check runs in, which is the workspace.
* A bare name (`dotnet`) is found on your search path and the usual Windows locations. The workspace folder is not searched for it.
* What the check itself starts is found according to your own environment's program search.

### No predefined checks

A new project may have nothing to build or test. A `custom` toolchain may say so:

```json
"toolchain": "custom",
"acceptance": "human",
"verification": []
```

Nothing is then run for you, and nothing is reported as verified: a task's verification is **unavailable** (`unavailable` in `aw status --json`), which is not a pass. The writable and
protected scope is still checked, and a violation fails the turn as usual. Required REVIEW and PROVE still run, and are told that no check was run. Only your ACCEPT can complete the task, so
`acceptance: none` is refused, both in the file and as `--acceptance none`. Add checks when there is something to run; tasks started afterwards use them.

## Trusting a project's commands

The configuration is part of the project, so whoever can change the repository can change it. **`.aw/agenticworkflow.json` is inert when read. AgenticWorkflow does not execute or authorize
project-defined command configuration until that command policy has been explicitly trusted locally by the user.** Opening, listing, showing, inspecting, validating, editing and diagnosing a
project start none of the commands it names.

**What you trust** is the project's command policy, and nothing else of the file:

| Part | Comes from |
|---|---|
| The commands the controller runs: each program, its arguments and their order, and the folder it starts in | `verification` |
| The commands agents may run without asking, beyond the read-only Git inspection every task has | `toolchain` and `allowCommands` |
| The commands the toolchain refuses besides the product's own | `toolchain` |

A project with none of these (a `custom` project without checks or `allowCommands`) needs no trust.

**How to trust.** In the cockpit, **Review and trust configured commands** shows the whole policy and records your trust when you press **Trust these commands**
([herdr.md](herdr.md#project-commands)). In a terminal:

```powershell
aw project trust-commands --workspace <repo>      # prints the policy, then asks you to type 'yes'
aw project untrust-commands --workspace <repo>    # withdraws every approval of this project
```

Without a terminal nothing is trusted unless `--yes` is given. This is a decision about your machine. It is not a [workflow gate](concepts.md#workflow-gates-versus-native-prompts), and no task
records it. It takes this explicit local trust operation: managed agent sessions are denied it and are not given a workflow signal that can grant command trust
([SECURITY.md](../SECURITY.md#what-the-workflow-enforces)).

**What follows from it:**

* Without trust, a new task is refused before any agent starts and before the task exists.
* Trust is for exactly one policy. Any change to the parts above needs a new review, however the file was changed; saving it from the cockpit or with `aw project update` trusts nothing.
  Descriptions, check ids, time limits, profiles, roles, the turn limit, paths and operating notes are not part of it.
* A started task is held to the commands [recorded with it](#defaults-and-started-tasks), not to the file as it is now. Earlier approvals stay, so such a task goes on after the project's commands
  have changed.
* Continuing a task (answer, approve, request changes, continue, and recovery after a controller restart) needs its commands trusted, and the controller asks again before each agent session, turn
  and check. After `untrust-commands` a task therefore stops before the next of these. Accept and abort run nothing of the project and stay available.
* To trust the commands of an older task again, the configuration has to give those commands when you trust them.

**Where it is kept.** In `projects\<key>\command-trust.json` under the [state root](#what-is-stored-locally): for you, on this machine, and for the workspace's folder, so a clone elsewhere is
reviewed on its own. No file in a repository grants it, and a state root inside the workspace trusts nothing.

**What it does not cover:**

* It covers each command as written, not what that command goes on to run. `dotnet test` runs the project's code and build files, and a script runs whatever it contains at that moment. Trust the
  commands of a project only if you trust its content.
* A check runs as your own code, with your rights: the [commands no agent session runs](#commands-no-agent-session-runs) are a limit on agents, not on checks. Trust never lifts that limit.
* Pi asks no permission for any command, so there the commands approved for agents restrict nothing ([pi.md](pi.md#limitations)).
* Files that a harness reads from a project itself (hooks, permission rules, extensions) are governed by that harness and its own project trust.
* It does not stop programs running as your user from writing the record ([SECURITY.md](../SECURITY.md#threat-boundary)).

## Editing the configuration

The cockpit's **Edit project configuration** and the commands behind it, `aw project config` and `aw project update` ([cli.md](cli.md#project-configuration-requests)), change the file as
one complete configuration:

* it is validated as `aw run` would read it; if anything is wrong, every problem is reported and nothing is written;
* it replaces the file in one step, and only while the file is still the one that was loaded. If it changed meanwhile, the update is refused as a conflict: load it again and make the change
  there. Nothing is merged or overwritten;
* a save that changes nothing leaves the file as it was. A change writes the whole file;
* saving never [trusts a command](#trusting-a-projects-commands).

**While tasks are active, use the cockpit or `aw project update` for project configuration changes if you want AW to recognize the change as person-authorized.** A change saved that way is not
counted as work of any task. A change made by other means while a task is under way appears in its workspace like any other change to a [protected path](#agenticworkflows-own-files-are-protected): it can fail
the task's turn, or refuse an ACCEPT of the result that was recorded before it. This tells the product's own saves from other writes; it cannot tell one program running as you from another
([SECURITY.md](../SECURITY.md#threat-boundary)).

## Defaults and started tasks

When a task is created, the effective settings it needs from the configuration are recorded with it: the toolchain, the turn limit, the verification checks, the writable and protected paths, the
commands the agent may run without asking, the operating notes and the configuration's path. Its objective, execution strategy, ACCEPT setting and [role bindings](#profiles-and-role-bindings) are
part of its history. Everything the task does later (continuing, answering, approving, requesting changes, repair after a failed check, review or proof, recovery after a failure or a controller
restart) works from that record.

* Editing the configuration, or deleting it, changes nothing about a task that exists. The new defaults apply to tasks created afterwards.
* To change one task, [rebind one of its roles](#changing-a-tasks-bindings). That is an explicit change to that task alone, and the profile you name is read from the configuration as it is now.
  Nothing else of a task's settings can be changed; to work under new settings, start a new task.
* The record cannot be edited. A task whose record is missing, damaged or not what was written is not continued (`aw status` and `aw abort` still work); the configuration is never used in its
  place.
* A product update may refuse more than before (for example another command agents may never run); that applies to existing tasks too.

## AgenticWorkflow's own files are protected

Everything in `.aw\` (or a file or link named `.aw`) is a protected path of every task, whatever `scope` says: a task whose work creates, changes or deletes any of it fails verification,
like any protected-path violation. Where a link leads the configuration to another file of the repository, that file is protected too.

This is detection, not prevention: nothing is made read-only, and you can edit these files at any time. The content of `.aw` is observed even if Git ignores it.

## Commands no agent session runs

Every session AgenticWorkflow manages refuses these, whatever its harness and role, and nothing in a project allows them again:

* Git operations that change the index, history, branches, remotes or configuration: `git add`, `commit`, `push`, `pull`, `fetch`, `clone`, `checkout`, `switch`, `branch`, `merge`,
  `rebase`, `reset`, `restore`, `clean`, `stash`, `tag`, `remote` and `config`. The whole subcommand is refused, its listing forms included (`git branch`, `git remote -v`). What Git a
  session can run is described under [Git in agent sessions](#git-in-agent-sessions).
* `dotnet nuget`, `dotnet publish` and `dotnet pack`.
* The download commands `curl` and `wget`, and PowerShell's `Invoke-WebRequest` and `Invoke-RestMethod` with their short names `iwr` and `irm`.
* AgenticWorkflow's own command line, `aw`: its operations are a person's.

A `flutter` project also refuses `flutter pub` and `dart pub`. Claude Code's `WebFetch` and `WebSearch` tools are denied too.

In both harnesses the [tool guard](claude-code.md#the-tool-guard) reads each shell command before it runs and recognises these commands in their direct and common wrapped shell forms.
The agent is told the operation is not allowed in a managed session, and no approval changes that. Text that only mentions a command, such as a search pattern, is not refused.

**What this is not.** It is best-effort recognition of command lines, not a sandbox or a network filter. A command assembled from variables or encoded, a Git alias, and what a script or
another allowed program runs (a build, a test, a check) are not seen. Nor is a command run by anything other than the harness's shell tools, such as an MCP server or extension you added
yourself. See [SECURITY.md](../SECURITY.md#threat-boundary), [claude-code.md](claude-code.md#the-tool-guard) and [pi.md](pi.md#limitations).

## Git in agent sessions

AgenticWorkflow automatically allows only a deliberately small set of simple Git inspection forms and does not try to understand Git beyond them. In every managed session, whatever its
harness and role, a Git command is one of three things:

* **Supported inspection**, which is allowed: that one Git command and nothing else, with `git` written exactly so at its start, one of the subcommands below, its listed options, and plain
  revisions, patterns and paths (everything after `--` is a path).
* **A refused operation**: the Git subcommands that change the repository's state, history, remotes or configuration, listed [above](#commands-no-agent-session-runs).
* **Anything else**, which is unsupported and refused as well: other subcommands and options, global options (`git -c …`, `git -C <dir>`, `git --no-pager`), variables or other words before
  `git`, `git` named by a path or as `git.exe`, Git handed to another shell (`cmd /c`, `bash -c`, `powershell -Command`), and Git as part of a larger shell expression: redirected, piped,
  chained (`&&`, `||`, `;`, a new line) or substituted. As in a [locked session](concepts.md#proof-contract-first), the characters ``; & | < > ` $ ( ) { }`` make an expression wherever
  they appear, in quotes too, so search for such text with the agent's own search tool.

| Subcommand | Supported options |
|---|---|
| `status` | `--short`, `-s`, `--porcelain` |
| `diff` | `--stat`, `--name-only`, `--name-status`, `--cached`, `--staged`, `--check` |
| `log` | `--oneline`, `--stat`, `--name-only`, `--name-status`, `-p`, `-n <number>`, `-<number>` |
| `show` | `--oneline`, `--stat`, `--name-only`, `--name-status` |
| `grep` | `-n`, `-i`, `-l`, `-w`, `-F`, `-E` |
| `ls-files` | `--others`, `--exclude-standard` |
| `rev-parse` | `--short`, `--abbrev-ref`, `--show-toplevel` |
| `blame` | none |

Both refusals come from the [tool guard](claude-code.md#the-tool-guard) before any permission prompt, and no approval or project setting lifts them: a permission you give a harness is not a
workflow decision. This rule is about Git only; other commands follow the harness's ordinary permission handling. A verification check may run any Git command, because AgenticWorkflow runs
checks itself; an agent's own attempt at one that is outside these forms is refused.

**Boundary.** This is not a Git sandbox. Git aliases, configuration, attributes, hooks, pagers and the programs Git itself starts (an external diff or text conversion, for example) are not
modelled, and neither are variables an earlier command set or other state a shell keeps. Your local Git configuration is part of the environment you trust.

## Profiles and role bindings

A **profile** is a reusable name for "this harness, this model, this reasoning". `aw harnesses` prints what each installed harness offers to choose, and the cockpit's setup form
selects from the same answer. The profiles of a project are exactly those its file defines: none is built in, and a name that is not defined is refused, never replaced by another. The members:

| Member | Meaning |
|---|---|
| key (profile id) | Lowercase letters, digits and `_ . : -`. At most 32 profiles. |
| `harness` | `claude-code` or `pi`. |
| `model` | Optional. One plain token, opaque to AgenticWorkflow; the harness adapter decides whether it is valid. Omitted means the harness's own setting. |
| `reasoning` | Optional. Likewise. Omitted means the harness's own setting. |
| `description` | Optional, at most 200 characters. Shown to people. |

Values may contain letters, digits and `. _ : / @ + [ ] -`, start with a letter or digit, and be at most 100 characters. There is **no** member for arguments, environment variables, commands
or credentials: a profile is data, and the adapter builds the launch from it. Each harness's mapping and validation of `model` and `reasoning` are in [claude-code.md](claude-code.md) and
[pi.md](pi.md).

```json
"profiles": {
  "claude-default": { "harness": "claude-code" },
  "claude-main":    { "harness": "claude-code", "model": "opus", "reasoning": "high" },
  "pi-main":        { "harness": "pi", "model": "provider/model-id", "reasoning": "high" }
}
```

`claude-default` chooses no model and no reasoning, so Claude Code uses its own. `provider/model-id` is a placeholder for an exact entry of Pi's model list.

A **role binding** says "role X uses profile Y". `roles` sets the project's defaults. The cockpit's New task form, and
`aw run --primary-profile / --worker-profile / --reviewer-profile / --prover-profile`, override them for one task.
Rules:

* The Primary is always bound when a task starts. Every other role that is named or has a default is bound then too, whatever the execution strategy, and nothing is started for it. A Worker
  must be selected under `delegate_execution`, a reviewer or prover when REVIEW or PROVE is required.
* A role is never given another role's profile, and nothing is substituted. An unknown profile or an unsupported harness stops the start and names it.
* A role the task cannot start without (the Primary, the Worker under `delegate_execution`, a required reviewer or prover) must also be launchable then: its program present, its model and
  reasoning accepted. Any other selected profile is checked when its role is first wanted; if it cannot be launched, the task stops there and says why. Make it launchable on this machine
  (the program, the model), or [rebind the role](#changing-a-tasks-bindings) if it never started, and resume.
* The resolved configuration of every bound role (harness, model, reasoning, a fingerprint) is **recorded with the task** and is what is launched, on the first start and on every resume.
  Editing the configuration later, a profile or a default, never changes an existing binding.
* If a role gets a job mid-task and has no binding (a required stage, or a delegation), the task stops (`missing_binding`) and lists the role, why it is needed, and the compatible profiles. Bind one, then
  resume the workflow:

```powershell
aw bind <run-id> --role reviewer --profile claude-review
aw continue <run-id>
```

### Changing a task's bindings

You may replace a role's binding in one task with `aw bind`, as long as that role has never **materialized**: no agent session of it ever started successfully in this task. Selecting a
profile does not materialize a role, and neither does a launch that failed.

* The Primary materializes when the task starts and is never rebound.
* A Worker, reviewer or prover can be rebound until its first session starts. From then on its binding is immutable, also if it later becomes unavailable (`already_bound`).
* Only the named role of the named task changes. Nothing is started or resumed, and the task's history records the old and the new profile.
* Binding the profile a role already has is a no-op, unless the profile's definition changed since: binding it again records the new definition.

In the cockpit this is **Change … profile** on the task ([herdr.md](herdr.md#a-tasks-roles)).

A task's binding is changed only by this explicit [human control operation](../SECURITY.md#what-the-workflow-enforces). There is no fallback, editing the configuration changes no
existing binding, and agents are given no workflow tool for rebinding.

## What is stored locally

Everything AgenticWorkflow records is on your computer, under the state root: `%LOCALAPPDATA%\AgenticWorkflow`, or the folder `AGENTICWORKFLOW_HOME` names. Each task has a folder
`runs\<task-id>\`:

| File | Contents |
|---|---|
| `workflow.db` | The task's authoritative event history (SQLite): the objective and task text, questions and your answers, Request Changes feedback, proposals, decisions and semantic revisions, gates, role bindings and materialization with each session's native identifier, delegations and handbacks, verification results, review and proof state with their findings and evidence, conclusions that no project change is required, and every other event. |
| `metadata.json` | The workspace and configuration paths, the creation time and digests. |
| `execution-settings.json` | The immutable snapshot of the effective [execution settings](#defaults-and-started-tasks) the task works from, including check commands and operating notes. |
| `outcome.json` | How the latest stretch of work ended and why. |
| `approved-artifacts\` | An exact copy of every [specification file](concepts.md#the-what-as-project-files) a WHAT or HOW proposal of the task offered. Absent for a task that proposed none. |
| `unjudged-turn.json` | On a task with a [WHAT or HOW stage](concepts.md#the-what-as-project-files), while a turn has not been judged: the paths and digests it started from, no file content. |
| other files | The agents' native conversation references and operational records (what is working on the task, where it is shown, a pending native prompt, continuation notes) and lock files. |

Beside `runs`, `controller\controller.log` holds the controller's one-line events, and `projects\` records the configuration changes the product saved and the
[command policies you trusted](#trusting-a-projects-commands). While an agent session runs, its settings and
the records of its workflow signals and observed commands are kept in `%TEMP%\AgenticWorkflow\evidence` and removed when the session ends (a killed process can leave them behind). Claude Code and
Pi keep their own conversation history where they normally do. Uninstalling keeps the state root.

Task and workflow text is stored as written, unencrypted. Provider credentials are not stored in profiles, and AgenticWorkflow is **not a secrets vault**: do not put passwords, API keys or other
secrets in task text, answers, feedback, operating notes or anything else the workflow records.

## Settings outside the file

| Setting | Meaning |
|---|---|
| `AGENTICWORKFLOW_HOME` | Absolute path of the state root (default `%LOCALAPPDATA%\AgenticWorkflow`). A root inside the workspace is refused. |
| `AGENTICWORKFLOW_NOTIFY=toast` | Also show a best-effort Windows toast when an agent waits for you in its own session. Off by default. |
| `AGENTICWORKFLOW_TIMING=1` | Print phase timings to stderr after a run. |
