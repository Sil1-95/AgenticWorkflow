# Concepts

AgenticWorkflow runs a coding agent (Claude Code or Pi) through a **human-gated, adaptive workflow**. The agent supplies the intelligence; the **controller** supplies the authority: it
records decisions, runs the verification itself, and is the only thing that can complete a task. This page explains the ideas you need to use and maintain it.

## Stages

A task moves through some or all of these stages. Only IMPLEMENT and VERIFY always happen.

| Stage | What happens | Who decides |
|---|---|---|
| **CLARIFY** | An agent asks one question it cannot resolve from the repository. The task waits. | You answer. Answering approves nothing. |
| **WHAT** | The Primary proposes the requirements: objective, required behaviour, scope, constraints, non-goals, acceptance conditions. | You approve, request changes, or abort. |
| **HOW** | The Primary proposes the implementation strategy: components, data and control flow, compatibility, risks, verification approach. | You approve, request changes, or abort. |
| **IMPLEMENT** | The Primary, or a Worker it delegated to ([execution strategy](#execution-strategy)), changes the workspace in its native session, within the task's [scope](#verification-and-evidence). | The agent, within its tool policy. VERIFY judges the changes against the scope. |
| **VERIFY** | The controller runs the configured checks (build, tests, …) against the working tree. A failure sends the agent a repair turn, up to `maxTurns`. A project left [unchanged](#when-nothing-changes) needs the agent's explicit conclusion first. | The controller. The agent's own claim of success is never evidence. |
| **REVIEW** | A *fresh*, read-only reviewer session reads the implementation and submits one structured report: pass, or changes required with findings. | A reviewer bound to its own profile. |
| **PROVE** | The Primary writes a *Proof Contract* (1–8 claims, each tied to evidence: a verification check, a current review pass, or a stated observation). A fresh read-only prover judges every claim. | A prover bound to its own profile. |
| **ACCEPT** | The result waits for your decision. Without this stage the controller completes work that passed verification itself. | You accept, request changes, or abort. |

A reviewer or prover is given authoritative state and the diff-relevant facts, never a transcript. It is launched with read-only restrictions, and any observed workspace modification
blocks the task: the change is not absorbed. A review or proof pass is never an ACCEPT.

## Adaptive composition

The stages after CLARIFY are not a fixed pipeline. A stage becomes **required** in one of two ways:

* **You require it**, when starting the task (`--require what,how,review,prove` on `aw run`, the *Require* options in the cockpit) or through the project's `acceptance` setting for ACCEPT.
* **The agent asks for it**, with a typed signal: `propose_what`, `propose_how`, `request_review`, `request_prove`, or `report_reclassification`.

Rigor is only ever added. A stage that became required stays required for that task; nothing de-escalates automatically. Requiring one stage does not imply another.

## Proof Contract first

While a task requires PROVE and has no Proof Contract for its current semantic revision, nothing is implemented:

* The Primary's session is **locked**. It can read, search, run one plain command at a time ([supported Git inspection](configuration.md#git-in-agent-sessions), or a configured check exactly as written) and use the workflow tools,
  `request_prove` among them. Every other tool is refused before it runs, whatever the harness's permission settings say, and approving a native prompt does not change that. Nothing can be
  delegated.
* Binding the contract unlocks the session and the same conversation carries on. That turn does not count against `maxTurns` (once per semantic revision).
* The controller also checks the workspace after a locked turn: if it changed, the task is blocked. Nothing is reverted.
* A configured check is a command you approved, so a locked session may run it; it executes your project's build or test code, and outputs Git ignores are not counted as changes.
* PROVE can become required after work began, and a contract belongs to one semantic revision. In both cases the work is kept, and further changes wait for a contract for the current one.

A runtime that cannot lock a session is refused for such a task, and a session whose hooks or extension do not run is ended before it is given any work
([the tool guard](claude-code.md#the-tool-guard)).

## Specification artifacts

AgenticWorkflow can tell a project's specification files (the OpenSpec layout: current specifications, and the proposal, design, tasks and specification deltas of one active change) from its
implementation, so that before implementation is permitted a Primary could write the active change's files and nothing else. No command or setting turns this on yet, so for every task you can start today
the rules above and the stages' own apply unchanged: see [write authority](architecture.md#write-authority-and-specification-artifacts).

## When nothing changes

An unchanged workspace is never a result by itself, even when every check passes. If the request is already satisfied, or needs no project change, the Primary says so with
`report_no_change`: a category (`already_satisfied` or `no_project_change_required`), a rationale and the evidence for it.

* Only the Primary can conclude this. A Worker reports what it found and hands the work back; a reviewer or prover judges the conclusion and never draws it.
* The controller accepts it only while nothing was implemented under the current semantic revision: the workspace is as the task started, or as earlier work left it, and no delegation is
  active.
* The conclusion is judged like any result: the checks run (a project with no check stays *unverified*), required REVIEW and PROVE apply to that state, and ACCEPT shows **No project change
  required** with the reason and evidence. It stops counting when the workspace or the task's meaning changes.
* A turn that changes nothing and concludes nothing gets one reminder. If the next one does the same, the task is blocked and can only be aborted.

## Workflow gates versus native prompts

Two kinds of "waiting for a person" exist, and they are always shown separately:

* A **workflow gate** belongs to AgenticWorkflow: a CLARIFY question, a WHAT or HOW proposal, the ACCEPT decision. It is durable (it survives restarts), bound to exact content, and decided in the
  cockpit or with `aw` commands. It needs no agent session.
* A **native prompt** belongs to the harness: a tool permission, a "trust this folder" question, a login. You answer it in the agent's own Herdr session. AgenticWorkflow observes that the
  agent is waiting, can open that session for you, and **never answers, allows or denies it**.

## Semantic revisions and currentness

Every decision that changes what the task *means* (a clarification answer, an approved WHAT or HOW, requested changes, a reclassification) creates a new **semantic revision**. Each gate
and each approval is bound to the revision, and to the exact content hash, it was made against. An approval is therefore *current* only while the thing it approved still stands.

* A decision against an older revision, or content that changed since you saw it, is refused ("stale"); the cockpit refreshes.
* **Reclassification:** when the agent finds concrete new evidence that an approved stage is wrong, it reports it. The approval becomes *invalidated* (still visible in the history, never
  rewritten), the dependent HOW, implementation and verification become stale, the workspace is kept as provisional work, and the same conversation proposes a revised stage. A stale verification
  can never complete a task.
* The task view always says why work moved backward or is blocked: a failed check, review findings that must be addressed, a proof claim that failed, or a reclassification.

## Roles, profiles and bindings

| Role | What it is |
|---|---|
| **Primary** (`primary`) | The task's own agent. Its session starts first and receives the task. It understands the task, proposes WHAT and HOW, asks for REVIEW and PROVE and, by default, does the work. |
| **Worker** (`worker`) | A separate, writable execution agent. It exists only once execution is delegated to it. |
| **Reviewer** (`reviewer`) | An independent, read-only session that reviews the implementation. |
| **Prover** (`prover`) | An independent, read-only session that judges the claims of a proof. |

A role is a responsibility; a *profile* names who can carry it: a harness, a model and a reasoning level. Each role a task uses is **explicitly bound** to a profile:

```text
role → profile → harness → model → reasoning
```

A project selects a default profile per role, and a task can override any of them when it starts.

* **A selection starts no session.** Only the Primary always takes part. The others start when the task has a job for them.
* **Nothing chooses a profile for you.** There is no fallback, and a role never reuses another role's profile unless you select that profile for it. A model or reasoning a profile leaves
  unset means the harness's own setting.
* **The binding is recorded with the task** and is what is launched, on every resume too. Editing the project file does not change an existing task. Changing a task's binding takes an
  explicit [human control operation](../SECURITY.md#what-the-workflow-enforces), and is possible only for a role that never started in the task.
* **A missing binding stops the task.** If it needs a role it has no binding for (the agent asked for a review and no reviewer is bound), it says which role and why, and waits for you to
  bind a profile.

When each profile is checked, and the exact binding rules: [configuration.md](configuration.md#profiles-and-role-bindings).

## Execution strategy

Every task has one execution strategy, fixed when it starts: the one you name for the task (`aw run --execution`, or the cockpit's *Execution strategy*), otherwise the project's
`executionStrategy`, otherwise `adaptive`. Which profiles are selected, and whether they differ, never changes it, and the strategy requires or waives no stage. The names below are shown
in the cockpit as **Adaptive**, **Primary only** and **Delegate execution**.

| Strategy | Who does the work |
|---|---|
| `adaptive` (default) | The Primary, in its own conversation. It may delegate to a Worker when another session has a concrete job with enough benefit to justify the handoff: a distinct capability or tool, keeping work apart from its context, context running short, a bounded unit worth splitting off, or replacing itself after a real stall. A configured Worker, a non-trivial task or a large change is not a reason. |
| `primary_only` | The Primary. Delegation is not offered and is refused. REVIEW and PROVE still start their own sessions when required. |
| `delegate_execution` | A Worker, in a conversation separate from the Primary's even when both use the same profile. The Primary understands the task, obtains the approvals it needs and delegates; it is launched with read-only restrictions. A trivial task gets the smallest possible delegation and no extra stages. The start is refused unless a Worker is selected. A Primary that changes the workspace, or never delegates, blocks the task. |

### Delegation

* The controller stops the Primary's session, starts the Worker and then records the delegation: the semantic revision, the Primary's and Worker's profiles, the brief, a reason (a category and
  a sentence) and whether the Primary chose it or your strategy required it. The Worker receives its work only after that.
* Delegating asks for no formal proof of its own. A task that requires PROVE for another reason is not delegated before its Proof Contract exists.
* The Worker receives its own context packet: the task, what was approved (WHAT, HOW), the proof obligations, the state of the workspace, the brief, the project's scope and rules, what people
  added and any open review or proof findings. It receives no transcript of the Primary.
* **One agent writes at a time.** The Worker implements and repairs its own work (a failed check, review findings, ordinary difficulty). It can ask a question, report new evidence or hand the
  work back. It cannot propose or approve stages.
* A Worker may **recommend REVIEW**. The recommendation approves nothing: the controller records why REVIEW was added and, after verification, starts a fresh read-only reviewer.
* A Worker never adds PROVE or writes a Proof Contract. When it finds a claim that needs formal proof, it reports new evidence or hands the work back; the Primary binds the contract and may
  delegate again. A contract that already exists applies to the Worker's work.
* The work returns to the Primary's **original conversation** when the Worker hands it back or the task gets a new semantic revision (an answer, requested changes, new evidence). New evidence
  takes the task back to the earliest stage it invalidates, and a gate opens only where one is required. The workspace is kept as it is. If execution is delegated again, the Worker's
  conversation is resumed.
* In an `adaptive` task with no Worker selected, a delegation stops the task. Bind one (`aw bind <run-id> --role worker --profile <id>`) and resume, or resume without one and the Primary
  decides again.
* If the selected Worker cannot be started, nothing is delegated, no other profile stands in and the task stops. Make that profile launchable and resume: the Primary's conversation continues
  and decides again. If no Worker session ever started in this task, you may instead
  [bind another profile](configuration.md#changing-a-tasks-bindings) before resuming.

## Verification and evidence

Completion is derived from controller evidence, never from the agent's words:

* The controller runs the configured checks itself (an executable plus an argument list; no shell). A check can be satisfied by the agent's own *authoritative* run of the same command
  (observed through Claude Code's hooks) when its recorded state matches the working tree exactly; otherwise the controller executes it. For Pi sessions the controller runs every check.
* Every check records who produced the evidence and why it was reused or re-run.
* The controller checks the writable and protected **scope** against the baseline it recorded. A change to a protected path, a change outside the writable scope or a moved Git `HEAD`
  fails verification. The agent gets a repair turn, and the task cannot complete while the change stands; if it remains after the last permitted turn, the task is blocked.
* Scope is not a filesystem sandbox: nothing stops the write. The check reads what Git reports, plus, on Windows, a tracked file or directory renamed by case alone, which Git may not report. It
  does not see ignored files (`.aw` excepted), files outside the repository, or what changes inside `.git` without moving `HEAD`. A Git submodule is observed only as a whole: once it counts as
  changed, further changes inside it are not distinguished, and untracked files alone do not make it count as changed.
* Completion needs passing controller checks and a current verification of the final working tree.
* A `custom` project may define no check. Its verification is then *unavailable*, never passed, and only your ACCEPT can complete a task
  ([configuration.md](configuration.md#no-predefined-checks)).

## Recovery at a high level

State is durable, so a task can always be inspected. A task is in one of a few states: running, awaiting a person, blocked, completed or cancelled.

* **Blocked, recoverable.** The agent or its host failed before its work could finish, during the first attempt or after you had decided something. **Resume workflow** (`aw continue`) retries
  the same work, in the same native conversation when there is one, with no new decision. The agent is told to continue from the current revision, and only its workflow signals and the
  controller's checks move the task on: what you or the agent write in its terminal while the task is blocked records nothing.
* **Blocked, not recoverable.** The verification stayed unresolved, a stage rule was violated, or nothing durable says what an interrupted agent was doing. Only **Abort** is offered; AgenticWorkflow
  never restarts an agent from a guess.
* **Controller restarted.** The next controller reconciles interrupted work before serving anyone: it resumes what followed a decision when that is provably resumable, leaves an interrupted
  first attempt blocked for you to resume, never starts a second agent beside an old one, and blocks the rest with a reason.
* **Missing binding.** Bind a profile to the role, then resume the workflow.

See [architecture.md](architecture.md#supervision-and-recovery) for how this is enforced.
