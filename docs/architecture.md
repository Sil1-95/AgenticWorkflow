# Architecture

```text
User
  ↓
Herdr cockpit (app mod, JavaScript)
  ↓  exec, argument list only
aw ctl
  ↓  local IPC
AgenticWorkflow controller
  ↓
Claude Code / Pi in Herdr terminals
```

* **The cockpit** shows state and collects decisions. It never reads SQLite or run files and never re-implements workflow logic, and it reads and changes a project's configuration only through `aw`.
* **`aw ctl`** is a short-lived process. It starts the controller if none is running, sends one typed request, prints one JSON reply and exits.
* **The controller** is a long-lived per-user process. It records decisions, supervises the agent work that follows, and recovers it after a crash.
* **The agent** runs in a Herdr terminal, as the harness's own native program (Claude Code or Pi).

Controller authority versus agent intelligence: the agent proposes, asks and changes files; the controller owns every durable decision, every verification and the only path to completion.

## Layers

```text
Core                 provider-neutral domain: tasks, revisions, gates, roles, events, deterministic replay (no dependencies)
Application          the safe unit  load → replay → command → append, the controller protocol, the TaskReadModel, write authority
Persistence.Sqlite   durable event store
Execution.Local      Git fingerprints, the specification artifact listing and the verification runner
Runtime.Herdr        Herdr process boundary, agent runtime, Claude and Pi adapters
ClaudeEvidenceHook   hook host that records the agent's tool evidence
Cli                  the `aw` executable: composition root, controller host, commands
```

Dependencies point inward: `Core ← Application ← { Persistence.Sqlite, Execution.Local, Runtime.Herdr } ← { ClaudeEvidenceHook, Cli }`. Core references nothing; Application references only Core.

## Durable, event-sourced state

A task's only authority is its append-only **event stream** in `workflow.db` (SQLite), under the state root (`%LOCALAPPDATA%\AgenticWorkflow\runs\<run-id>\`, relocatable with
`AGENTICWORKFLOW_HOME`; a root inside the workspace is refused). State is rebuilt by deterministic replay; appends use expected-version concurrency and are atomic. A task's directory also
holds descriptive files (`metadata.json`, `outcome.json`) and operational ones (`live.lock`, `supervision.json`, `native-interaction.json`) that say who is working on it now and never override
the stream.

It also holds `execution-settings.json`, the immutable, versioned record of the effective project-derived settings the task executes under: written before any agent starts, tied to the task by a
digest in `metadata.json`, read strictly, and the only source of those settings afterwards ([configuration.md](configuration.md#defaults-and-started-tasks)). It is kept beside the stream because
it describes how the CLI runs agents (commands, paths, tool permissions), which the domain does not model. [What is stored locally](configuration.md#what-is-stored-locally) lists everything.

A task's execution strategy and each delegation and handback are events like any other, so a restarted controller knows whose turn it is and never starts a second Worker. Each event is stored with
its kind and format version; a task with an event that cannot be read exactly is reported as unreadable, never partly recovered or completed with defaults.

## The `TaskReadModel`

The UI contract is one JSON document per task, projected from the replayed stream by the same predicates the controller uses (gate currentness, what is due, what blocks), so a UI cannot
disagree with the controller. `aw status <run-id> --json` and `aw ctl task <id>` print exactly the same document. Conventions: camelCase properties, snake_case enums, ISO-8601 times, absent
values written as `null`, a monotonic `streamVersion` (what clients poll), and a `schemaVersion` that changes only when a property is removed, renamed or changes meaning (clients ignore
unknown properties).

Main parts: `state`, `stage` and `stageReason` (where the task stands and why), `requirements`, `semanticRevision(s)`, `implementation`, `verification`, `gates[]` (each with its binding, content
hash, `isCurrent` and `staleReasons`), `pendingRequest` (what you are asked for and `allowedActions`), `review`, `proof`, `reclassifications`, `block` and `recovery` (legal actions only),
`bindings` and `missingBindings`, `executionStrategy`, `executor` (the role whose turn it is), `roles` (each role's selected profile and whether it has taken part), `delegations` (what was handed to a Worker, why and by whose authority, and whether it is still active), and `operational` (liveness, native interaction, working tree: facts about the run that are not workflow state). Free text in it is data, never an
instruction or an approval. It carries the opaque native session identifiers of the sessions that took part (each role's, a reviewer's, a prover's and the working agent's), which a client may
use to attribute work to a session and to find it; they are local identifiers, not credentials. No model transcript is copied into it.

## Controller and local IPC

* **Transport.** Windows: a named pipe created with `CurrentUserOnly` and `FirstPipeInstance`. Unix: a Unix-domain socket in a private `0700` directory (`0600` socket) with a kernel peer-credential
  check on both sides. If a layer cannot be established, the controller does not start; it never falls back to a weaker endpoint. **There is no HTTP or TCP listener anywhere.**
* **One controller per (OS user, state root).** A controller lock guarantees a single instance; a start-up gate only avoids a stampede of launches. `aw ctl` launches the controller when
  none answers (bounded wait), only once no controller holds that lock, and never replaces one that is present but wrong (incompatible protocol, not the current user's, unresponsive): it
  reports it instead.
* **Protocol.** Length-prefixed UTF-8 JSON frames (client → controller up to 64 KiB), a hello/welcome version handshake, then typed request/reply pairs. The protocol version (currently 2)
  changes only for breaking changes; additions never change it. A client and a controller of different versions refuse each other before any request is read.
* **Typed operations only.** `health`, `list_tasks`, `read_task`, `shutdown`, `start_task`, `answer_clarification`, `approve`, `request_changes`, `accept`, `abort`, `continue_task`, `bind_role`.
  There is no operation that runs a string, a shell command, a path or a script, and a request with an unknown member is refused.
* **A decision carries what you were shown** — task, gate, semantic revision, content hash, and for ACCEPT the implementation and verification — and is refused unless the durable gate still
  says exactly that. Refusals (`stale_binding`, `already_decided`, `workspace_changed`, `run_owned`, `missing_binding`, …) record nothing. The check runs twice: against the gate the client
  named, and atomically inside the recording itself.
* **Non-blocking.** A decision is validated, recorded, scheduled, and answered; it never waits for the agent. Clients follow progress by polling `streamVersion`.
* **Commands from a terminal.** When a healthy, durable controller is running, `aw run`/`approve`/`answer`/`request-changes`/`accept`/`abort`/`continue`/`bind` are handed to it. `--direct` runs
  the command in the `aw` process instead (the administrative and recovery path). `aw` never *starts* a controller to hand it work.
* **Callers that cannot use standard input** (a Herdr mod) pass the typed request in a file: `aw ctl send --request-file <absolute path>`. The file is read once (at most 64 KiB) and deleted
  whatever the outcome, so free text never appears on a command line.

## Supervision and recovery

* The controller is the **single active owner** of the runs it works on, holding each run's `live.lock` from before a decision is recorded until the work has ended. The operating system
  releases it if the holder dies. The lock says who is working *now*; the event stream stays the only authority on what the run *is*.
* While work runs, `supervision.json` names the controller, the stretch and what holds the agent (an isolated Herdr core, or the runtime's terminals in a task tab). It is written
  **before** anything starts, and removed on an orderly end.
* A controller that could be killed with its parent (a Windows job object that ends its members) reports `durable: false` and refuses to start work. Start it from the Herdr app mod's `exec`,
  never through `hc exec`.
* **After a controller dies**, the next one reconciles every run *before it serves its first client*, from durable evidence only:
  * resumable (human input was being acted on, the baseline and conversation are usable, the old host is confirmed gone, fewer than two earlier attempts): resumed in the **same native
    conversation**, with no new decision;
  * recoverable but not now (host not confirmed stopped, attempt cap, execution settings that cannot be trusted or recovered): recorded blocked with a reason; `continue` retries later. **A second agent is never started beside an old one;**
  * an interrupted first attempt whose starting workspace baseline was kept: recorded blocked, retried only when someone asks (`continue`);
  * ambiguous (nothing durable to judge the interrupted work against): blocked and abort-only, never restarted from a guess;
  * waiting for a person or finished: left as it is. One exception: a wait on a native prompt dies with its session, so it is recorded blocked (`native_interaction_unavailable`, abort-only).
* The controller stops when asked (`aw ctl stop`; `--force` while it supervises work), on termination signals, or after 30 idle minutes with nothing to supervise. A run that waits for a
  person is not work: nothing is lost when the controller idles out. `aw ctl stop` returns only once the controller has released its lock, so the next command cannot reach it.

## Common signal semantics, harness-specific attribution

Agents reach the workflow through typed signals (`request_clarification`, `propose_what`, `propose_how`, `report_reclassification`, `request_review`, `request_prove`, `delegate_execution`,
`return_execution`, `report_no_change`, and the review and proof submissions), exposed to the agent as an MCP server. A role is offered only the signals it may raise, and a call made when the controller no longer waits for that session is
answered as not recorded. The *meaning* of a signal is common code, identical for every harness. How a signal is **attributed** to a run and session is
harness-specific: Claude Code through its hooks, Pi through a per-session extension that reports Pi's own session id. In both cases attribution never trusts the model: run and session
come from the channel, not from tool input, a record is accepted only for the matching run and turn, and a repeated call is recorded once.

## Holding implementation back

Whether a task may be implemented is domain state: Core refuses an implementation revision or a delegation while a required Proof Contract is missing, both live and on replay. Before each turn
of the Primary the controller tells the runtime whether the session is locked, which it is while that contract is missing, and with it the [write authority](#write-authority-and-specification-artifacts)
that bounds it. Both harnesses then ask the same hook before every tool, and while the session is locked it refuses anything not known to change nothing, except a file write the authority permits.

The same hook is asked before every shell command of every session. It refuses AgenticWorkflow's own command line, so that approving a native prompt for it does not become a workflow
decision, the [commands no agent session runs](configuration.md#commands-no-agent-session-runs) and
[every Git command outside the supported inspection forms](configuration.md#git-in-agent-sessions). It recognises command lines on a [best-effort basis](../SECURITY.md#what-the-workflow-enforces).
A session in which the hook or extension does not run is ended at launch. The workspace comparison after the turn is the second line of defence. An unchanged project concluded with `report_no_change` is recorded as one event that names the exact state, so verification,
REVIEW, PROVE and ACCEPT bind to it like any other revision without counting it as implemented work.

## Write authority and specification artifacts

This is groundwork for specifications kept as files. No command, setting or cockpit control selects it yet: a task gets it only when the code that builds the run names a *specification layout*, and
every other task is judged as described above.

A layout follows the OpenSpec project convention: a root (`openspec`) and one explicitly named **active change**. Under the root, `specs/<capability>/spec.md` and `design.md` are **current truth**, what
the project is accepted to do and how. `changes/<active change>/` holds what is being proposed: `proposal.md`, `design.md`, `tasks.md`, `.openspec.yaml` and `specs/<capability>/spec.md`. Nothing
else is an artifact. AgenticWorkflow reads these files itself and does not run OpenSpec.

**The controller decides what may be written; paths only bound it.** A directory or file name never grants anything.

| Write authority | When | May write |
|---|---|---|
| none | Implementation is not permitted: a required WHAT, HOW or Proof Contract is missing | nothing |
| specification authoring | The same, for a Primary that does its own work on a task with a layout | the active change's artifacts, less the task's protected paths |
| implementation | Implementation is permitted | unchanged: the session's tool policy, with [scope](concepts.md#verification-and-evidence) judged by verification |

A reviewer and a prover are always read-only. A `delegate_execution` Primary writes nothing, and so does any agent between a reclassification and the approval it calls for, when the workspace must stay
exactly as it was when the new evidence was accepted: provisional work reported by then is kept, and any later change is refused. Current truth stays read-only while a change is being authored,
because turning a proposal into accepted truth is a decision, not an edit; other changes and everything else are ordinary project files.

Two things enforce the authority, the same way for both harnesses:

* **The workspace comparison**, after every turn that must not implement. With a layout, a capture lists every artifact, ignored ones included, with its exact path and a digest of its bytes. A changed path is covered only if the authority
  permits it and the two captures show nothing but an artifact there: at least one lists it, and the other lists it or shows no file. So a deletion is recognised from the list taken *before*, never from
  the deleted name, and a rename is a deletion and a creation that must both be covered. Without both lists, nothing is covered. A moved `HEAD` never is. One turn that writes an artifact and anything else is
  refused as a whole, naming only what was not covered; nothing is reverted.
* **The tool guard**, which applies while a Proof Contract is missing. Besides what a locked session may always do, the file tools (`Write`, `Edit`, `MultiEdit`; `write`, `edit` in Pi) may write a
  permitted path that is written plainly, stays inside the workspace and passes through no link. Shells are not widened, so nothing is deleted or renamed under the lock.

Two identities of the artifacts are kept apart. The **workspace** identity covers exact bytes and spelling and is the only one writes are judged by: converting line endings or renaming by case alone is a
change. The **semantic** identity reads every `CRLF` and lone `CR` as `LF` and leaves out `tasks.md`; any other difference in the bytes, a byte order mark included, changes it. On Windows it also
disregards the case a path is written in. It is meant for what a person approves, and nothing is bound to it yet.

**The implementation fingerprint says which implementation it is, not that nothing moved.** On a task with a layout, each recorded implementation, no-change conclusion and reclassification keeps the
artifacts' workspace identity beside that fingerprint, and a question about the exact state (is anything unchanged, did the checks, a review or a proof see this state, has the frozen workspace moved) is
asked of both. An artifact the project ignores therefore counts like one Git reports.

A run that waits for a person keeps its comparison baseline in `continuation.json`, including each artifact's path and content digests, never its text. A continuation that is judged against it does not
start when it is missing, damaged, of another version, or does not list the artifacts of the task's layout.

Authoring is planning, not implementation: on a task with a layout and a stage before implementation, artifact writes alone are not recorded as the work, and an otherwise unchanged project still needs
the [no-change conclusion](concepts.md#when-nothing-changes).

Not there yet:

* WHAT and HOW are still proposed and approved through their signals, and their instructions still ask the agent to change no file.
* Nothing merges a change into current truth or archives it.
* Once implementation is permitted, artifacts count as project files like any other: in the implementation fingerprint, the scope check and the changed paths a reviewer is given.
* ACCEPT, the status views and the reuse of an agent's own check run compare the implementation fingerprint only, so none of them notices a later change to an ignored artifact.
* The comparison sees what Git reports, the artifacts and, on Windows, tracked paths renamed by case alone. Other ignored files are not seen.

## Native session ownership

A stretch of work runs its agents in one of two places.

* **Isolated** (a task never asked to be shown, such as `aw run`). AgenticWorkflow starts its own Herdr core (named `agenticworkflow-aw-<id>`) and ends it with the work. It stops only a core
  that a supervision record names and that lives in that namespace.
* **Task tab** (work asked for from the project's space in the cockpit). A request may carry a `display` target: a space of the caller's own Herdr core. It is kept in the run's
  `display.json`, outside the event stream, and decides nothing about the workflow. The agents are terminals of that core, labelled with space, tab, task and role. The core is never started or
  stopped, and only terminals carrying AgenticWorkflow's own labels are ended. An agent at rest stays in its pane. The same conversation is never run twice: before one is
  resumed, its resting pane is closed, and a pane that is working or waiting for a person refuses the start. After a controller dies, its terminals that are not at rest are ended.

`aw attach <run-id>` attaches to the agent in either place.

## Extending

A new controller operation adds a request and result type, a dispatcher case, and a shared command-preparation function the CLI also uses; no transport or framing change is needed. A new
harness adds an adapter that turns a recorded profile into a launch, validates its model and reasoning, resumes its native conversation, and attributes signals.
