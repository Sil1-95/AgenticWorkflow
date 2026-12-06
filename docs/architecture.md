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
it describes how the CLI runs agents (commands, paths, tool permissions, the [specification layout](#write-authority-and-specification-artifacts) reserved for the task), which the domain does not model. [What is stored locally](configuration.md#what-is-stored-locally) lists everything.

A task's execution strategy and each delegation and handback are events like any other, so a restarted controller knows whose turn it is and never starts a second Worker. Each event is stored with
its kind and format version; a task with an event that cannot be read exactly, one written by a newer version included, is reported as unreadable, never partly recovered or completed with
defaults.

Each kind of content has one authority. **Project files** hold the content of a [WHAT](concepts.md#the-what-as-project-files) and of a [HOW](concepts.md#the-how-as-project-files). **The event
stream** holds the workflow's authority over them: which files a gate offered (paths, roles, digests and the identity of the set), for a HOW what it was designed against (a semantic revision and, where there is one, the approved WHAT), the decision
surface, the decision, its semantic revision and whether it still stands. It never holds the files' text. **`approved-artifacts\`** in the task's folder holds an exact, content-addressed
copy of every file a WHAT or HOW gate offered, named by the digest of its bytes. A copy answers "what exactly
did this decision apply to"; it is never edited, never given to an agent, and one that is missing or no longer matches its name is reported, never replaced by the project file.

## The `TaskReadModel`

The UI contract is one JSON document per task, projected from the replayed stream by the same predicates the controller uses (gate currentness, what is due, what blocks), so a UI cannot
disagree with the controller. `aw status <run-id> --json` and `aw ctl task <id>` print exactly the same document. Conventions: camelCase properties, snake_case enums, ISO-8601 times, absent
values written as `null`, a monotonic `streamVersion` (what clients poll), and a `schemaVersion` that changes only when a property is removed, renamed or changes meaning (clients ignore
unknown properties).

Main parts: `state`, `stage` and `stageReason` (where the task stands and why), `requirements`, `semanticRevision(s)`, `implementation`, `verification`, `gates[]` (each with its binding, content
hash, `isCurrent` and `staleReasons` (for an open gate: it may still be decided; for an approved WHAT or HOW: the approval still stands, which its own new semantic revision does not change, and only an invalidation, a newer proposal of the stage or a later requirement change, or for a HOW a strategy change, ends); a WHAT or HOW gate carries its decision surface and the files it binds, never their text, and a HOW gate what it was designed against), `pendingRequest` (what you are asked for and `allowedActions`), `review`, `proof`, `reclassifications`, `block` and `recovery` (legal actions only),
`bindings` and `missingBindings`, `executionStrategy`, `executor` (the role whose turn it is), `roles` (each role's selected profile and whether it has taken part), `delegations` (what was handed to a Worker, why and by whose authority, and whether it is still active), and `operational` (liveness, native interaction, working tree, `whatFiles` and `howFiles`, whether the files of the waiting or approved WHAT and HOW still say what they did, `finalization`, what accepting the pending ACCEPT gate will promote and archive, its fingerprint and whatever blocks it, and `finalizationRecovery`, an unfinished finalization of the project, its owning run and whether it needs a person, and `unavailableActions` (see below): facts about the run that are not workflow state). A task list entry carries `recoveryConflict` for a run whose recovery needs a person, and the list carries `unlistedRecovery` for one no entry shows; ordinary automatic recovery is reported by neither. Free text in it is data, never an
instruction or an approval. It carries the opaque native session identifiers of the sessions that took part (each role's, a reviewer's, a prover's and the working agent's), which a client may
use to attribute work to a session and to find it; they are local identifiers, not credentials. No model transcript is copied into it.

**What is legal and what can be done now.** `pendingRequest.allowedActions` is workflow legality: what the task's state permits. A fact outside the workflow can still make such a decision be refused. `operational.unavailableActions` names the blockers of that kind the host currently knows of, each as `action` (a value of `allowedActions`), `reason` (`approved_specifications_changed`, `approved_specifications_unavailable`, `specification_recovery_blocked`, `offered_specifications_changed`, `offered_specifications_unavailable` or `offered_specification_copy_unavailable`) and `explanation`, for a person. A client that wants only what can be clicked now combines the two: allowed, and not listed. `allowedActions` is never narrowed by it, so a client that ignores the field reads what it always did. The list is not exhaustive: so far it covers `answer` and `approve`, so an action it does not name can still be refused when it is made. `approve` is listed for an open WHAT or HOW whose offered files differ from the project's, cannot be read, or whose preserved copy is missing (`offered_*`), and for a HOW whose approved WHAT's files no longer match (`approved_specifications_*`); it is found by the very check the approval makes (`ApprovalFilesPreflight`), and `aw status` then names the reason instead of offering `aw approve`. Files that cannot be read only while an unfinished finalization that recovers by itself guards them are not listed, because `aw answer` recovers it first.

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
* **A recorded decision is never answered as refused.** An ACCEPT whose finalization did not finish is answered as recorded, with `unfinishedFinalization` (`needsPerson`, `conflictPath`, `detail`).
  `recorded_unreadable` says an operation was recorded and the task cannot be read; `internal_error` says neither way.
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
  * an unfinished [finalization](concepts.md#recovering-an-interrupted-finalization) the run owns is recovered first. A run whose ACCEPT is recorded is only ever completed that way: never resumed, blocked or restarted;
  * waiting for a person or finished: left as it is. One exception: a wait on a native prompt dies with its session, so it is recorded blocked (`native_interaction_unavailable`, abort-only).
* The controller stops when asked (`aw ctl stop`; `--force` while it supervises work), on termination signals, after 30 idle minutes with nothing to supervise, or when its automatic recovery of finalizations
  fails unexpectedly. A run that waits for a
  person is not work: nothing is lost when the controller idles out. `aw ctl stop` returns only once the controller has released its lock, so the next command cannot reach it.

## Common signal semantics, harness-specific attribution

Agents reach the workflow through typed signals (`request_clarification`, `propose_what`, `propose_how`, `report_reclassification`, `request_review`, `request_prove`, `delegate_execution`,
`return_execution`, `report_no_change`, and the review and proof submissions), exposed to the agent as an MCP server. A role is offered only the signals it may raise, and a call made when the controller no longer waits for that session is
answered as not recorded. The *meaning* of a signal is common code, identical for every harness. How a signal is **attributed** to a run and session is
harness-specific: Claude Code through its hooks, Pi through a per-session extension that reports Pi's own session id. In both cases attribution never trusts the model: run and session
come from the channel, not from tool input, a record is accepted only for the matching run and turn, and a repeated call is recorded once.

## The durable task context

A model's conversation is temporary working state. AgenticWorkflow does not guarantee what a model remembers; it guarantees that every fact a managed agent needs to be correct over time is
recorded outside the conversation, readable by a person and retrievable by whoever acts on it, or is a file of the project. So no compaction is detected, no token count or context size is
inspected, nothing tracks what a conversation received, and a compacted, replaced or new conversation changes nothing about what is authoritative.

The **task context** is a read model projected from the task's history and, for the work, the run's recorded settings:

| View | What it holds |
|---|---|
| `current` | The semantic revision and workflow state, the approved WHAT and HOW in force (identity, files and digests) and the task exactly as given |
| `history` | One entry for every later semantic revision, in order (requested changes, answers, proposals sent back, approvals, recorded reclassifications), each with its source and the recorded words |
| `work` | The rules the work is held to (workspace, scope, prohibitions, what is reserved for a person, the checks, operating notes); the latest implementation and whether it is current, with a no-change conclusion that stands; the verification of the current implementation; the Proof Contract in force; review and proof findings; the delegation or handback in force; and who holds the work |

It is no second record: nothing in it is summarized, shortened or written by a model, and no event is rewritten for it. An approval that no longer holds stays in the history and is not
presented as authority, and evidence about an earlier state is never called current. Nothing records whether later work took an earlier change up, so none is dropped; where approved files in
force settle a point raised before their approval, the files govern. Specification files, project files and command output are not copied into it, and neither are the
[observations a proof cites](concepts.md#what-a-proof-cites) or their references: those stay with the proof in the history and in the task's read model.

* **A person** reads it with [`aw context`](cli.md#reading-a-tasks-context) or in the cockpit's [Agent context](herdr.md#the-agent-context) card, in any state of the task.
* **An agent** reads it with `read_task_context`, a read-only tool of the same MCP server that carries the [signals](#common-signal-semantics-harness-specific-attribution). It takes a view
  and a cursor, never a task or a run: before each turn the controller writes the context into the session's own channel, which is outside the project and deleted with the session. Reading
  records nothing and approves nothing, and nothing checks that it was read.
* **A session's own view.** For an agent, `work` begins with what the session is: its role, assignment, what it may change and how it carries the assignment out, and for a reviewer or prover
  the paths that changed. It holds only the evidence its role works from: a reviewer is given neither the Proof Contract nor the Primary's brief, a prover not the brief. The authority it
  states is the one the controller enforces.
* **Pages.** Long content comes in pages of about 12,000 characters, each naming the cursor of the next. An entry is never cut or left out. The page size limits one response and nothing
  else: no history is too long for a task to be continued, reviewed or proven. The work is replaced as the task moves, so a cursor into work that has since changed is refused and it is read
  again from the start.

Every managed session needs this reader. A runtime that cannot give it to a session starts none and sends nothing (`task_context_unavailable`): the run is blocked, and can be continued once
the session can have it.

## What an agent is told: context packets

Every message of an assignment carries a **context packet**: orientation, not memory. It is a projection of the task's history, its specification layout, the write authority of the turn and
the workspace comparison, built for the message, rendered the same way for every role, never stored and authoritative for nothing. How a stage is written, the project's rules and the tools on
offer are said beside it. The native conversation is resumed when it can be, but a task does not depend on it, and no transcript is replayed or summarized.

| Packet | Who is sent it | What it holds |
|---|---|---|
| complete | The first message; a new Primary conversation; a resumed one after an interrupted attempt, which may never have received what it was sent; every Worker delegation, reviewer and prover | The task as given, the semantic revision, how to read the task context, the anchors, the state of the work and its evidence, the open obligations and findings that concern the role, and the assignment |
| current | A conversation that is running or was resumed, beside what is new | The semantic revision, how to read the task context, the anchors, the note on provisional work and the assignment |

* **What is new is said directly.** An answer, requested changes, new evidence or a reopened stage reaches the conversation that acts on it in the same message. A new Primary conversation is
  also given the change recorded last, and so is a Worker delegated to again after the task changed, with the cursor from which to read what changed since its previous delegation. No other
  earlier change is repeated, so a message does not grow with the history.
* **Anchors** name an approved WHAT or HOW: the change, the identity of the approved set, what it was approved or designed against, and each file with its role and digest. The agent reads the
  files. No file content is sent, so a packet grows with the number of files, not with their size.
* **The assignment** says what the agent is there to do, what it may change, worded from the [write authority](#write-authority-and-specification-artifacts) the turn is held to, and what to do
  when the work cannot be done as it stands.
* **Not a copy of the work.** A message carries the part of the work it is about. All of it stays readable in the `work` view, which is what an agent falls back on when its conversation no
  longer holds it.
* **Independence.** A reviewer and a prover are sent state and evidence, never the working agent's messages or account of its work.

## Holding implementation back

Whether a task may be implemented is domain state: Core refuses an implementation revision or a delegation while a required Proof Contract is missing, both live and on replay. Before each turn
of a Primary or Worker the controller gives the runtime the [write authority](#write-authority-and-specification-artifacts) of that turn. Whenever it is narrower than ordinary implementation,
both harnesses ask the same hook before a tool, and it refuses a file write the authority does not permit. While a required Proof Contract is missing the session is **locked** as well: the hook
refuses anything not known to change nothing, except such a permitted write.

The same hook is asked before every shell command of every session. It refuses AgenticWorkflow's own command line, so that approving a native prompt for it does not become a workflow
decision, the [commands no agent session runs](configuration.md#commands-no-agent-session-runs) and
[every Git command outside the supported inspection forms](configuration.md#git-in-agent-sessions). It recognises command lines on a [best-effort basis](../SECURITY.md#what-the-workflow-enforces).
A session in which the hook or extension does not run is ended at launch. The workspace comparison after the turn is the second line of defence. An unchanged project concluded with `report_no_change` is recorded as one event that names the exact state, so verification,
REVIEW, PROVE and ACCEPT bind to it like any other revision without counting it as implemented work.

## Write authority and specification artifacts

Every task started by `aw` has a **specification layout** reserved for it: the root `openspec` and one **active change**, `aw-<run id>`. The controller names it before any agent starts and
records it with the task's execution settings; it is never derived from conversation text or chosen by an agent. Under the root, `specs/<capability>/spec.md` and `design.md` are **current
truth**; `changes/<active change>/` holds `proposal.md`, `tasks.md`, `.openspec.yaml` and, per capability, `specs/<capability>/spec.md` (the WHAT) and `specs/<capability>/design.md` (the HOW). Nothing else is a specification artifact. When these
files exist and who may write them, in terms of the workflow: [the WHAT as project files](concepts.md#the-what-as-project-files).

**The layout is in force only for a task with a WHAT or a HOW stage**, which the controller reads from the task's history: that stage is required, was asked for by reclassification, or
was proposed. Until then nothing under the root is listed, read, permitted or recorded for it, and the task is observed, authorized and fingerprinted like one without a layout. The stage is never
withdrawn, so a layout in force stays in force. A reclassification that adds it is recorded with the specification identity found then, and the next turn of the Primary gets the change's
directory and the authority to write it; a delegating Primary is relaunched for that, because its read-only launch cannot write.

**The controller decides what may be written; paths only bound it.** A directory or file name never grants anything.

| Write authority | When | May write |
|---|---|---|
| none | A reviewer or prover; a held-back Worker; and a Primary held after new evidence that left no stage to be written | nothing |
| specification authoring | A Primary of a task with a WHAT or HOW stage while a required WHAT, HOW or Proof Contract is missing, or while it must delegate | the active change's artifacts, less the task's protected paths; once the WHAT is approved, only `design.md` and `tasks.md`; once the HOW is approved, only `tasks.md` |
| implementation, keeping the specification | Implementation on a task with a WHAT or HOW stage | the session's ordinary permissions, except current truth, the change's proposal, specifications and metadata once a WHAT is approved, and its design once a HOW is approved |
| implementation | Implementation on any other task | the session's ordinary permissions, with [scope](concepts.md#verification-and-evidence) judged by verification |

On a task with neither stage, a Primary that is held before implementation has the authority **none**.

Two things enforce the authority, the same way for both harnesses:

* **The workspace comparison**, after every turn. With a layout in force, a capture lists every artifact, ignored ones included, with its exact path and a digest of its bytes. While implementation is not permitted,
  a changed path is covered only if the authority permits it and the two captures show nothing but an artifact there: at least one lists it, and the other lists it or shows no file. So a
  deletion is recognised from the list taken *before*, never from the deleted name, and a rename is a deletion and a creation that must both be covered. Without both lists, nothing is covered.
  While implementing, only a change to a controller-owned specification file is refused here. A turn that changes anything not covered is refused as a whole, also when it signalled
  something; nothing is reverted. A moved `HEAD` is never covered before implementation, and verification refuses it afterwards.
* **The tool guard.** The file tools (`Write`, `Edit`, `MultiEdit`, `NotebookEdit`; `write`, `edit` in Pi) are refused a path the authority does not permit; while it is narrower than
  implementation, a permitted path must also be written plainly, stay inside the workspace and pass through no link, and notebooks are never permitted. Shell commands are judged by the
  guard only under the [Proof Contract lock](concepts.md#proof-contract-first), which allows no change by them. Elsewhere a shell write to a controller-owned file is not prevented, only
  detected after the turn.

**Assurance sessions.** A reviewer or prover may run commands, so it is held to its candidate by comparison alone, never by predicting what a command does. It starts only on the workspace
that is exactly the verified implementation, which the controller keeps in `continuation.json` as the baseline of a retry. Once its session has ended, and whatever its turns came to (a
verdict, none, an unusable one, a failed turn or runtime, an unanswerable native wait), the workspace is compared with that candidate. A difference blocks the task, with nothing recorded
and no recovery. Only an unchanged candidate lets the verdict be recorded or the other outcome stand. A workspace that has moved by the time a due review or proof is retried is refused
(`candidate_changed`): it is neither judged, adopted nor verified again, and the task goes on once the verified files are restored.

**A turn that is never judged.** With a layout in force, before a turn of any role is sent the controller writes what it starts from to `unjudged-turn.json` in the task's folder: the
workspace comparison state, the artifacts' paths and digests, and what was controller-owned (nothing of the change, the approved WHAT, the approved design, or both). It is removed once the ended turn has been judged (a reviewer's or prover's by the comparison above). If the runtime fails,
the process dies or the turn does not end, it remains, and the next stretch compares current truth and, where they applied, the approved files with it before anything is taken as a baseline,
any agent is asked to work or any gate opens. A difference ends the task as a specification violation. A record is used only if it agrees with the task: it must list the task's own
specification root and change, and say exactly what the task has approved was controller-owned. A record that cannot be read or does not agree stops the stretch and
is kept; one that cannot be written keeps the turn from being sent. Nothing is reverted, and the comparison cannot tell an agent's late write from an edit a person made meanwhile.

### Offering and approving a WHAT

1. The agent's `propose_what` signal carries current specification paths, a summary and decisions: no file content.
2. The controller reads the artifacts itself and composes the set (the change's proposal, specifications and metadata, plus the declared current specifications).
3. It writes each file's bytes to `approved-artifacts\` and then reads the files again. Only if the second reading composes the same set, byte for byte, is the gate opened over it. Anything
   else records nothing; the agent is told why while it has a turn left. A copy left without a gate is harmless.
4. An approval, from any process, requires that the files still compose to the recorded identity and that every copy can be read back and matches its digest, and only then records the
   decision. A continuation first checks that its baseline and layout are usable, so a decision is never recorded for work that could not start.

### Offering and approving a HOW

The same steps, for a design made against the intent that stands:

1. `propose_how` carries further current design paths, a summary and decisions: no design text. It counts only on a task with a HOW stage and, where the task also has a WHAT stage, an approved
   WHAT.
2. The controller first compares the files of an approved WHAT, where there is one, then composes the set: the change's capability designs (`specs/<capability>/design.md`, each a **target**), the
   current design of each target as its base, and the declared current designs of other capabilities, which are read-only **dependencies**. A change with no capability design, or with only a generic
   `design.md` that names no capability, is refused before any gate opens, in the ordinary repair flow. A WHAT's sibling designs are not bound unless declared. The set names its **basis**: the semantic revision whose intent the design answers and, where there is a WHAT, that approval's gate, semantic
   revision and identity. The WHAT's own files are not listed again.
3. It preserves the bytes, reads the files (and the WHAT's) again, and opens the gate over exactly that set against the stream version it started from. The domain refuses, on replay too, a basis
   that is not the one in force: another semantic revision, a missing WHAT, or a WHAT the task does not have.
4. An approval requires that the basis still stands (an approved WHAT's files compose to its identity), that the design files compose to the gate's, and that every copy can be read back.

The **HOW identity** covers the layout, the whole basis and each design file's path, role and text digest, so the same files proposed under another intent are another design. It is a type of its
own: neither a WHAT identity nor an implementation fingerprint can stand for it. A HOW gate stops standing as soon as a newer WHAT gate is opened after it, and an approved one when the WHAT is
reclassified.

A decision that depends on an approved WHAT or HOW (approving a HOW, answering a question, accepting a result) composes the files again before recording anything, and is refused, with the
history unchanged, if they differ or cannot be read. Requesting changes and aborting grant nothing and stay available where the gate allows them.

One specification file read into memory may hold at most 4 MiB, and the files of one observation at most 32 MiB together. A file over either limit is refused by path before it is read
whole. Files under the root that are not artifacts are not read.

Three identities are kept apart. A file's **raw** digest covers its exact bytes and names its copy. Its **text** digest reads every `CRLF` and lone `CR` as `LF`; a byte order mark and any
other difference change it. The **WHAT identity** is taken over the layout and each file's path, role and text digest, and is what an approval is about: before anything relies on the
approval the controller composes the files again and compares. A difference is recorded as a reclassification, of the WHAT or of the HOW, that the controller itself found.

**The implementation fingerprint says which implementation it is, not that nothing moved.** Each recorded implementation, no-change conclusion and reclassification also keeps the artifacts'
exact (workspace) identity, and a question about the exact state (is anything unchanged, did the checks, a review or a proof see this state, has the frozen workspace moved) is asked of both.
An artifact the project ignores therefore counts like one Git reports. Evidence from an agent's own run of a check is only ever reused within the turn that produced it, and a verification
belongs to one semantic revision, so nothing judged under an earlier WHAT or HOW stands for the work under a new one.

A run that waits for a person keeps its comparison baseline in `continuation.json`, including each artifact's path and content digests, never its text. A continuation that is judged against it does not
start when it is missing, damaged, of another version, or does not list the artifacts of the task's layout.

Limits:

* Only the controller's [finalization on ACCEPT](#finalization) changes current truth; concurrent changes are not reconciled, and a change that no longer applies cleanly blocks its ACCEPT instead of
  being rebased.
* ACCEPT and the working-tree status compare the implementation fingerprint and the files of the approved WHAT and HOW. A later change to an ignored artifact outside those sets (`tasks.md`,
  other current specifications and designs, and designs on a task without a HOW stage) is not noticed by them.
* The comparison sees what Git reports, the artifacts and, on Windows, tracked paths renamed by case alone. Other ignored files are not seen.
* For a task with a WHAT or HOW stage, the specification areas must be ordinary files and directories holding UTF-8 text within the size limits above: a link in them, or a file that is not, stops
  that task from observing the project. Other tasks are unaffected.

## Finalization

A task with an approved WHAT or HOW needs ACCEPT even where it is configured without acceptance: the **effective** acceptance (`WorkflowTask.EffectiveAcceptance`) is derived from the approved
artifacts, and the configured one is never rewritten. A task without either completes as configured. The finalization fingerprint is mandatory at the service boundary, and replay enforces the same
rules as the write path: a history that completes such a task without an accepted ACCEPT gate is rejected, and nothing but the completion may follow an ACCEPT.

| Kept | Where | What it is |
|---|---|---|
| Journal | `finalization\` in the run's folder | The plan, and the exact content before and after of every file. Written before the ACCEPT is recorded. |
| Pending record | `projects\<key>\pending-finalization.json` under the state root | Which run, gate and fingerprint a project's finalization belongs to, and where recovery stopped. While it exists the project's specification files are not authoritative. |
| Ownership lock | `finalization.lock` beside it | One process finalizes, recovers or decides for a project at a time. |

The order is journal, pending record, `GateDecided(Accept)`, promotion, archive, verification, COMPLETED, cleanup. Recovery reads the run's history, never the record, to learn whether the person
accepted. Before anything is written, the journal must be whole and be the one the record names, and each kept file must match its digest; a destination must hold the accepted content or the one it
replaces. Anything else stops recovery with the reason recorded. Read-only commands never repair.

A running controller looks at the pending records under its state root and retries each that is not noted as blocked, with a delay that doubles from 1 second to at most 30 and no limit on attempts. An
attempt is the same recovery every other path makes, under the same ownership lock: it starts no agent and records no decision, only the completion of an ACCEPT already recorded. A failure that may pass
by itself (a held file, a busy store) notes nothing; a conflict or damaged material is noted in the record, which ends the retries. A durable controller does not serve without this: should the retrying
itself end unexpectedly, the controller logs it and stops, without restarting it in place, and the next controller reconciles at start-up.

Once the ACCEPT is appended, the call that recorded it no longer fails: whatever interrupts it is returned beside the recorded decision, and a reply that cannot carry the task still says that it is
recorded (`recorded_unreadable`). Only when the append failed and the history cannot be read to tell is neither claimed: nothing prepared is discarded, and the next recovery follows the history.

These guarantees cover a process or machine that stops. They are not a transaction across files for programs that read the specifications while a finalization runs, and projects are coordinated only
within one state root.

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
