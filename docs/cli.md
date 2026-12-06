# Command line

**Herdr is the normal way to use AgenticWorkflow** ([herdr.md](herdr.md)). The `aw` command line is for development, administration and recovery, and for scripting the same operations the
cockpit performs. `aw --help` and `aw <command> --help` are authoritative for syntax.

`aw --version` prints the installed product version; the controller, the evidence hook and the cockpit of a release all carry the same one.

## Everyday commands

| Command | Does |
|---|---|
| `aw show [--workspace <dir>]` | Validates the project configuration and what a run with its defaults needs in order to start, and prints what it would use. Starts nothing. Exit 2 if not ready. |
| `aw run [options] "<task>"` | Starts a task: the agent works, the controller verifies, then the task completes, or opens the ACCEPT gate when ACCEPT is required (acceptance `human`, or an approved WHAT or HOW to finalize). |
| `aw runs [--limit n]` | Lists recent runs (id, state, start, workspace, first line of the task) to find an id again, saying where an ACCEPT is required to finalize specifications and which accepted run is still finalizing or blocked in recovery. Reads durable state only. |
| `aw status <run-id> [--json]` | Replays the run's event stream and shows its state, pending gate and recovery options. `--json` prints the [read model](architecture.md#the-taskreadmodel), where `pendingRequest.allowedActions` is what the workflow permits and `operational.unavailableActions` what is known to be refused now. |
| `aw answer <run-id> --question <id> --text "…"` | Answers the agent's CLARIFY question. Approves nothing. Refused while the files of an approved WHAT or HOW differ or cannot be read. |
| `aw approve <run-id> --gate <id>` | Approves a WHAT or HOW proposal; the agent continues in its own conversation. `--gate` is required: an approval always names what it approves. A proposal is refused once its files differ from what was offered or cannot be read, and a HOW designed against a WHAT also once that WHAT's files do. |
| `aw spec show <run-id> [--gate <id>] [--artifact <path> \| --all] [--working]` | [Reads a WHAT or a HOW](#reading-a-what-or-a-how): its decisions and files, and their content as offered. Read-only. |
| `aw context <run-id> [--history [--after <revision>] \| --work] [--page [--cursor <cursor>]] [--json]` | [Reads a task's context](#reading-a-tasks-context): the task as given, what is approved, every later change of it and the current work. Read-only. |
| `aw accept <run-id> [--gate <id>] [--finalization <fingerprint>]` | Accepts the result at the ACCEPT gate; the task completes. For a task with an approved WHAT or HOW, the controller first [promotes it into the current specifications and archives the change](concepts.md#finalization-what-accept-does-to-the-specifications); `aw status` shows what (and why your ACCEPT is required even where the project is configured without acceptance), and `--finalization <fingerprint>` is required: an acceptance without it, or with a stale one, is refused with nothing recorded. No agent or model is involved. |
| `aw request-changes <run-id> --feedback "…" [--gate <id>]` | Declines a gate and sends feedback; the agent's native conversation resumes. |
| `aw continue <run-id>` | Resumes the workflow after a runtime failure interrupted its work (the first attempt, or what followed your decision). For an accepted run whose finalization was interrupted, [completes it](concepts.md#recovering-an-interrupted-finalization). Records no new decision. |
| `aw bind <run-id> --role <primary\|worker\|reviewer\|prover> --profile <id>` | Binds a role the task needs to a project profile, or [replaces the binding](configuration.md#changing-a-tasks-bindings) of a role that never started. Starts nothing; then `aw continue`. |
| `aw abort <run-id>` | Cancels a blocked task, or stops one waiting at a gate without deciding it. |

Options for `aw run`: `--workspace <dir>` (default: current directory), `--acceptance none|human`, `--require
what,how,review,prove`, `--execution adaptive|primary_only|delegate_execution` ([execution strategy](concepts.md#execution-strategy)), `--primary-profile / --worker-profile /
--reviewer-profile / --prover-profile <id>`, `--task-file <file>`, and `--interactive` / `--non-interactive` (whether someone attends
native prompts; by default attended when input and output are a terminal). The configuration is always the [workspace's own](configuration.md#where-it-is). `what` and
[`how`](concepts.md#the-how-as-project-files) are separate requirements: with both, the WHAT is approved first and the design is made against it; with `how` alone, there is no WHAT. A HOW is written per capability, as `specs/<capability>/design.md` in the change.

Mutating commands are handed to a running controller when one is healthy; `--direct` runs them in the `aw` process to their outcome instead (the administrative and recovery path). A routed command
returns once the decision is recorded and scheduled; follow with `aw status`. Through the controller, work refused because the project's commands are not trusted has the error code
`commands_not_trusted`.

## Reading a WHAT or a HOW

A [WHAT](concepts.md#the-what-as-project-files) and a [HOW](concepts.md#the-how-as-project-files) are files in the project; `aw spec show` reads what a gate offered.

* Without options it prints the proposal awaiting a decision, else the latest WHAT or HOW proposed (`--gate` names another, such as the approved WHAT of a design): its state, identity,
  summary, decisions and files, and whether the project files still match it. For a HOW it also says what it was designed against: an approved WHAT, with whether that WHAT's files still
  match, or else the task's intent at a semantic revision.
* The summary also says what changed, so nothing you already know is reread: a new design as an outline; a design that replaces a current one as a line diff against it; a WHAT as its requirement delta
  against the current specification; and a revised proposal first as what changed since the proposal you last decided. `--changes` prints only that. It is a reading aid: approving binds the complete
  artifacts and what they were made against.
* `--artifact <path>` prints one of its files and nothing else; `--all` prints every one under a `===== path =====` line. Both read the copy kept when the proposal was offered, so they show
  what a decision was about even after the project changed.
* `--working`, with either, prints what the project holds now instead.

A byte order mark is left out, and control characters other than line breaks and tabs are shown as `?`. A kept copy that is missing or damaged is reported (exit 4) and nothing is shown in its
place. A run that proposed neither, or a path that is not one of the gate's files, is a usage error (exit 2).

## Reading a task's context

`aw context` reads the [durable task context](architecture.md#the-durable-task-context), the same one the task's agents read, in any state of the run.

* Without options it prints the semantic revision and workflow state, the approved WHAT and HOW in force (files by digest, never their content) and the task exactly as it was given.
* `--history` prints every change since, oldest first and complete: requested changes, answers, proposals sent back, approvals (saying whether each is still in force) and recorded evidence,
  each with its semantic revision and the recorded words. `--after <revision>` prints only the later ones.
* `--work` prints the current work: who holds it and what they may change, the rules it is held to, the implementation, verification, Proof Contract, findings and delegation. An agent's own
  view of the same record begins with what its session is.
* `--page` prints one bounded page of the chosen part, the pages the agents read, and `--cursor <cursor>` reads on from the cursor a page named. With `--json` the answer is
  `{schemaVersion, taskId, view, semanticRevision, text, nextCursor}`. A cursor that was not given for that part, or one into work that has since changed, is refused (`invalid_cursor`,
  exit 2).
* `--json` without `--page` prints the whole context, meaning and work, as one document.

Control characters other than line breaks and tabs are shown as `?` in the text forms. An unknown run is exit 3, an unreadable one exit 4; the work also needs the run's recorded settings.

## Controller, project and session commands

| Command | Does |
|---|---|
| `aw ctl health` | Controller identity, version, transport and protocol versions. Starts the controller if needed (`--no-start` to forbid). |
| `aw ctl tasks [--workspace <dir>] [--limit n]` / `aw ctl task <task-id>` | The task list, every project's or with `--workspace` one project's (the same folder however its path is written), or one task's read model (the same document as `aw status --json`). The limit applies after filtering. A run that records no workspace appears only in the unfiltered list. An entry carries `recoveryConflict` when the run's [finalization recovery](concepts.md#recovering-an-interrupted-finalization) needs a person, and the reply `unlistedRecovery` for one no entry shows. |
| `aw ctl send [--request-file <absolute path>]` | Sends one typed request (JSON on standard input, or from a file that is read once and deleted). This is how the cockpit drives workflow operations. A request that starts agent work may carry `display` (`space`, and `session`, by default the caller's `HC_SESSION`) to show the agents in a [task tab](herdr.md#agents-in-the-tasks-tab). |
| `aw ctl stop [--force]` | Stops the controller and returns once it has stopped. Refused while it supervises work, unless `--force`. |
| `aw ctl serve` | Runs the controller in the foreground, for debugging. |
| `aw project inspect [--workspace <dir>]` | Describes a workspace as JSON: configuration missing, invalid (with the problems) or ready (profiles, checks and where the project's commands stand), plus conventional checks the files suggest. Runs nothing the project names. |
| `aw project init --workspace <dir> --request-file <path>` | Creates `.aw\agenticworkflow.json` from confirmed choices ([request](#project-configuration-requests)), validated by the strict parser. Never overwrites a file. |
| `aw project config --workspace <dir>` | Prints the configuration as editable JSON (`config`) with the `fingerprint` of the file it was read from, or its state and problems. Exit 2 if it is missing or invalid. |
| `aw project update --workspace <dir> --request-file <path>` | Replaces the configuration with a complete new one ([request](#project-configuration-requests)), only while the file still has the expected fingerprint ([editing](configuration.md#editing-the-configuration)). Prints the result as JSON. Exit 0 saved or unchanged, 13 conflict, 2 refused; nothing is written unless it exits 0. |
| `aw project trust-commands [--workspace <dir>] [--yes] [--fingerprint <fp>] [--json]` | Prints the project's [command policy](configuration.md#trusting-a-projects-commands) and, once you type `yes`, trusts it on this machine. Without a terminal it needs `--yes`. `--fingerprint` trusts only the policy that has it (exit 13 otherwise). `--json`, which needs both, answers with one JSON document. |
| `aw project untrust-commands [--workspace <dir>]` | Withdraws every approval of the project's commands on this machine. |
| `aw harnesses` | Prints, as JSON, what each harness offers here: whether it can be used, its models and reasoning levels, and how the models are known (`listed`: all it can run; `offered`: what its model picker reports, not necessarily all; `named`: only the names its help mentions; `none`). Gives no agent any work and makes no model call. |
| `aw doctor [--workspace <dir>] [--json]` | Diagnoses the installation and the machine: version, files, state folder, controller, Git, Herdr, Claude Code and Pi, the cockpit and (inside a project) its profiles. One `PASS`, `WARN` or `FAIL` line per check. Starts no agent, makes no model call; it may start the controller, as any client does. Exit 33 if a check failed. |
| `aw attach <run-id> [--describe]` | Attaches to the agent's terminal (where native prompts are answered), in a task tab or in the task's isolated Herdr session. `--describe` prints one JSON document and always exits 0; the reason is inside it. |

### Project configuration requests

`init` takes one JSON object with the same meaning as the [configuration](configuration.md) it creates; unknown members are refused. `update` takes
`{ "expectedFingerprint": "…", "config": { … } }`, where `config` is that same object, complete: what it leaves out is removed from the file. `aw project config` prints both values to start
from. The file is read once, then deleted.

```json
{
  "toolchain": "dotnet",
  "profiles": [ { "id": "claude-main", "harness": "claude-code", "model": "opus" } ],
  "roles": { "primary": "claude-main" },
  "executionStrategy": "adaptive",
  "verification": [ { "id": "build", "executable": "dotnet", "arguments": ["build"] } ],
  "writable": ["src/**"],
  "protected": [".git/**"],
  "acceptance": "human",
  "maxTurns": 3
}
```

## Exit codes

Exit codes are a stable contract. Every outcome that is not a completion prints a message naming the exact next step.

| Exit | Meaning |
|---|---|
| 0 | Completed (verified with no acceptance required, or accepted); also success for read-only commands. |
| 1 | Internal error. |
| 2 | Usage or configuration error, unmet prerequisite, or [project commands that are not trusted](configuration.md#trusting-a-projects-commands). Nothing was launched. |
| 3 / 4 | Run not found / run state unreadable (for `aw spec show`, also a kept copy that cannot be read). |
| 11 | Agent startup blocked (typically an untrusted folder). `aw` never answers trust prompts. |
| 12 | Verification still failing after `maxTurns`; recorded blocked, abort-only. |
| 13 | Workflow state, or what `--fingerprint` or a configuration update named, moved on under the command; nothing further recorded. |
| 14 | Runtime failure (agent or Herdr); recorded blocked. `aw status` says whether `aw continue` can retry it. |
| 15 | A native prompt needed a person and nobody was attending; recorded blocked, abort-only. |
| 16 | Aborted. |
| 17 | Awaiting your ACCEPT: verified, or not verified because the project defines no check (the output says which). |
| 18 | A decision was refused (stale, unknown or already decided gate; no open gate; working tree or approved specification files changed; no longer the candidate a due review or proof verified; a kept specification copy unreadable; not recoverable; a binding of a role that already started). Nothing was recorded. |
| 19 / 20 / 22 | Awaiting your CLARIFY answer / WHAT approval / HOW approval. |
| 21 / 23 | WHAT / HOW stage violated (workspace changed before approval, or never proposed); blocked. |
| 24 / 27 | REVIEW / PROVE required but no reviewer / prover profile is bound. Bind one with `aw bind`, then `aw continue`. |
| 25 / 28 | The reviewer / prover modified the workspace; blocked. |
| 26 / 29 | Review / proof still failing after the last permitted turn (for a proof, also after a fresh prover re-checked an unchanged candidate and failed it again). |
| 39 | The proof is inconclusive; blocked, in one of two states the headline tells apart. `EVIDENCE REQUIRED`: the working agent had its one opportunity and left the candidate unchanged, so make the evidence or condition available, then `aw continue` runs a fresh prover over the same candidate (refused if the workspace changed). `REPAIR OPPORTUNITY PENDING`: the turn limit came before that opportunity, so evidence is not yet said to be required and `aw continue` gives the working agent the opportunity first. |
| 30 | PROVE required but no valid Proof Contract was submitted, or the project was changed before it was bound; blocked. |
| 31 / 32 | `aw ctl`: no healthy controller could be reached or started / incompatible protocol (client and controller speak different versions; stop the controller with the `aw` that started it). |
| 33 | `aw doctor`: at least one check failed. |
| 34 | The execution strategy was violated: under `delegate_execution` the Primary changed the workspace or never delegated; blocked. |
| 35 | Execution was delegated and no Worker profile is bound. Bind one with `aw bind`, then `aw continue`. |
| 36 | Execution was delegated and the selected Worker could not be started; nothing was delegated. Make its profile launchable (or, if no Worker ever started, bind another with `aw bind`), then `aw continue`. |
| 37 | The agent changed nothing and did not [conclude that no change is required](concepts.md#when-nothing-changes); nothing was verified or completed; blocked. |
| 38 | Current specifications or the files of an approved WHAT or HOW, which are [controller-owned](concepts.md#the-what-as-project-files), changed during an agent's turn, an interrupted one included; blocked. |
| 40 | `aw accept`: your ACCEPT is recorded and stands, and finalizing it did not finish, so the run is [not completed yet](concepts.md#recovering-an-interrupted-finalization). Not a refusal. With `--direct` (or no running controller) the command ends there: a running controller retries it, `aw continue <run-id>` tries at once, and the next controller start recovers it. |
| 130 | Interrupted with Ctrl+C. The task is recorded blocked; only `aw abort` cancels it. |

## Recovery

`aw status <run-id>` states what is legal. A recoverable block offers `aw continue`; a block that cannot be resumed safely offers `aw abort` only; a missing binding offers `aw bind` then
`aw continue`. Both are described in [concepts.md](concepts.md#recovery-at-a-high-level). If the controller died, run any `aw ctl` command (`aw ctl health` is the lightest): the next controller reconciles interrupted
runs before serving. Until then `aw status` shows the run's last durable state (RUNNING) and says that no controller has reconciled it yet; what can be done with it is known only afterwards. `aw continue` and `aw abort` also work with no controller, after proving nobody owns the run.

An accepted run that is not completed offers neither retry nor abort: its [finalization is recovered](concepts.md#recovering-an-interrupted-finalization) by the running controller, which retries it by
itself, when a controller starts, by `aw continue <run-id>`, or by the next command that decides or starts a run in the project. When it cannot continue, the refusal (exit 2 for `aw run`, 18 otherwise) and `aw status` name the reason,
and `aw status` asks for the repair before `aw continue` can complete the run.

## State and safety

Run state lives outside the repository ([architecture.md](architecture.md#durable-event-sourced-state)). `aw` never modifies the target repository's Git history, index, stash, branches or
remotes. Agent sessions [refuse](configuration.md#commands-no-agent-session-runs) commit, push and similar commands, and `aw` itself. A task's text is
[stored locally](configuration.md#what-is-stored-locally): do not put secrets in a task.
