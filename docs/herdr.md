# The Herdr cockpit

The cockpit is a Herdr app mod. It lets you use AgenticWorkflow without a terminal: set up the project of the space you are in and edit its
configuration, start a task with the profiles you choose, watch Claude Code or Pi work in panes of the task's tab, decide workflow gates, answer the agent's own prompts, recover,
complete or abort. The [`aw` command line](cli.md) stays for debugging, administration and recovery.

## Install

The cockpit is installed by the release's `install.ps1` ([getting-started.md](getting-started.md#2-install)): a **copy** of the mod in `<Herdr home>\mods\agenticworkflow` (Herdr home is
`%HERDR_APP_HOME%` if set, otherwise `~\.config\herdr-app`) and one small settings file, `<Herdr home>\agenticworkflow\config.json`, holding the absolute path of the installed `aw`. It never
stores a secret and never touches AgenticWorkflow's own state or any other Herdr mod. Updating re-runs `install.ps1`, which replaces the copy exactly (no file of the old version is left);
`uninstall.ps1` removes the copy and the settings file.

The cockpit, `aw` and the controller are one release with one version. The cockpit notices when it is not: if the controller it reaches reports another version, the cockpit says so at the top of
its view, and `aw doctor` reports a cockpit that is older or newer than `aw`. The cure is always to re-run `install.ps1` from the release you want.

## Open it

* **Command palette:** press **Ctrl+Shift+P** and run **Open AgenticWorkflow** (search `agenticworkflow`, `workflow` or `aw`). This opens a normal Herdr tab.
* **From a script or terminal** (an alternative, and useful for debugging):
  `herdr-app do tab.new --name "AgenticWorkflow" --mod agenticworkflow` opens a tab, and `herdr-app do mod.open --name agenticworkflow` opens the cockpit as an overlay.
* If the palette entry is missing, check that a space is open and that the mod is installed as a copy rather than a link (Herdr lists the entry only for a real folder under `mods/`),
  then run `aw doctor`.

## The project and its tasks

The cockpit works on one project: that of the Herdr space it is opened in. It looks at where the space's first terminal is, then at the folder the space was made in, and takes the nearest
folder at or above it that holds a [project configuration](configuration.md#where-it-is) or is a Git repository (never climbing into your home folder). If those two places are different projects, you can switch between
them. There is no path to type.

The task list shows **this project's tasks only**, with **New task** and **Edit project configuration**, or **Set up AgenticWorkflow** where there is no configuration yet. A project with no
task says so; another project's tasks never fill the list. A folder is recognised as the same project however its path is written (letter case on Windows, separators, links and junctions),
and two folders that only share a name are two projects. A task whose record names no workspace appears only in the global list, `aw ctl tasks` (see [cli.md](cli.md)).

Each task shows its state, current stage and why, and what it waits for. A task whose [accepted finalization](concepts.md#recovering-an-interrupted-finalization) cannot be recovered without you is
listed first, ahead of waiting questions and decisions, with the reason, and counted in "need you"; one that recovers by itself is not. A recovery that cannot be attributed to a task (its record
cannot be read) is a card for the project above the list, counted once; an accepted task of the project then reads **Accepted — not completed**. The list refreshes by polling the task's `streamVersion`; notifications are sparse and only for tasks that need you.
**Refresh** and **Tasks** also pick up the space you are in now.

**Choose another folder…** (New task) opens Herdr's folder picker. A task is never started for one project from another project's space:

* the folder is this space's project: it is used;
* another space is about it: the cockpit offers to go to that space;
* no space is about it: the cockpit offers to open a new space for it. Nothing is created until you press that button, and the new space has Herdr's usual shell tab beside the cockpit's.

Spaces on other machines are not supported. A cockpit tab stays with the space it was opened in.

## New task

| Field | What it does |
|---|---|
| What should be done | The task, given to the Primary. |
| Execution strategy | **Adaptive** (the Primary decides whether separate execution has a concrete benefit), **Primary only** (the Primary does the implementation itself) or **Delegate execution** (the Primary owns the task and the Worker implements it). See [concepts.md](concepts.md#execution-strategy). |
| Primary | Owns the task. Always starts. |
| Worker | Used only when execution is delegated. Required with Delegate execution. |
| Reviewer | A fresh, independent review when required. |
| Prover | An independent proof when required. |
| ACCEPT | Whether the result waits for your decision. A task with an approved WHAT or HOW needs it whatever is selected. |
| Require | WHAT, HOW, REVIEW and PROVE, each on its own. The execution strategy adds and removes none of them. |

The project's defaults are selected. What you change applies to this task only, and is recorded with it when it starts; later changes to the project do not move it. Each profile is shown as
`profile id → harness → model | native default → reasoning | native default`.

**A selected profile starts nothing.** Only the Primary is sure to run. So a profile that cannot run here holds the task back only for a role the task cannot start without: the Primary, the
Worker under Delegate execution, a required Reviewer or Prover. Any other selection is kept, with a note, and checked when its role is first wanted. Nothing is ever replaced or switched for
you: what is wrong is said beside the field. A role the project has a default for always has a selection; **None** is offered for the others.

## Project commands

A project's verification checks and the commands it approves for agents run only once you have [trusted them on this machine](configuration.md#trusting-a-projects-commands). Where a project has
any, **New task** and the configuration form say where they stand: **not trusted on this machine**, **changed: review required** or **trusted on this machine**. Until they are trusted, no task
can start.

**Review and trust configured commands** lists each check with the folder it runs in, each command agents may run without asking and what the toolchain refuses besides. Only **Trust these
commands**, under that list, records your trust, and only for what the list shows: if the commands changed meanwhile, it shows them again. **Not now** records nothing. Saving the configuration
trusts nothing; when what was saved needs a review, the list is shown at once. Withdraw trust with `aw project untrust-commands` ([cli.md](cli.md#controller-project-and-session-commands)).

## Set up or edit a project's configuration

**Set up AgenticWorkflow** creates `.aw\agenticworkflow.json`; **Edit project configuration** changes it. Both use the same form: profiles (name, harness, model, reasoning, description), the
defaults for new tasks (execution strategy and the profile of each role), toolchain (`dotnet`, `flutter` or `custom`), verification checks, writable and protected paths, ACCEPT and the
agent turn limit. The cockpit never writes the file itself: `aw` validates what you confirmed with the same strict parser `aw run` uses ([configuration.md](configuration.md)). Suggested
checks come from the project's files and are shown with their evidence; they become values only when you confirm them. There are no fields for a shell command, environment or extra
arguments; a file's `allowCommands` and `operatingNotes` are kept as they are.

* **Starter profile.** Setting a project up starts with one proposed profile, `claude-default` (Claude Code, **Harness default** model and reasoning), selected for the Primary. Rename,
  change or remove it like any other: only what you save is written, and editing later shows exactly that.
* **Errors are at the field.** A field is checked when you leave it, and its message changes or disappears as you correct it. Saving with something wrong writes nothing, marks every field
  concerned and takes you to the first.
* **Names.** Type any name for a profile or a check. The id it is saved under (lowercase letters, digits and `. _ : -`) is shown under the field before anything is written.
* **Harness, model and reasoning** are selected from what `aw harnesses` reports on this machine. Pi's models are the exact list Pi gives. Claude Code's are those its own model picker
  reports here ([claude-code.md](claude-code.md#models)), which need not be every model your account can use: **Other model…** takes an exact name or alias, marked as not verified.
  **Harness default** leaves the value out. A choice that stops being valid, for example after changing the harness, is marked and blocks saving until you choose again; nothing is replaced
  for you. A harness that cannot be used here says why and cannot be chosen; that includes Pi while it lists no model. A profile you leave untouched is saved as written, also where its
  harness is not installed.
  The harnesses are asked again each time: after installing, configuring or logging into one, press **Refresh** or open the form again. No restart is needed.
* **No checks yet.** A `custom` project may have none, if you ACCEPT every result; its work is never reported as verified
  ([configuration.md](configuration.md#no-predefined-checks)). `dotnet` and `flutter` need at least one.
* **Changed meanwhile.** If the file changed after you opened the form, nothing is saved. Your entries stay on screen; **Reload** replaces them with the file as it is now. Nothing is merged.
* **Existing tasks** keep their own settings, role bindings and execution strategy; the new defaults apply to tasks started afterwards
  ([configuration.md](configuration.md#defaults-and-started-tasks)).
* **While tasks are active**, change the configuration here or with `aw project update`, so that the change is recognised as yours and not as a task's work
  ([configuration.md](configuration.md#editing-the-configuration)).

Editing the project changes future defaults. To repair one task, change that task's role (below).

## Gates

| Gate | Controls |
|---|---|
| CLARIFY | Answer |
| WHAT, HOW | Approve, Request changes, Abort task |
| ACCEPT | Accept, Request changes, Abort task |

**A WHAT card** shows the summary, each decision with the file that states it, the files an approval binds (current specifications and the change's own), and whether the project files still
say what was offered. **Read the specification files** shows each file as it was offered; a very large one is cut on screen, and says so. Once the files differ the card says what changed, and
only **Request changes** and **Abort task** apply.

**A HOW card** shows the summary, each technical decision with the design file that states it, what the design was made against (the approved WHAT it belongs to, or, without a WHAT, the
semantic revision whose intent it answers), what changed (a design against the current one it replaces, or since the proposal you last decided), the design files an approval binds (each capability design of the change, the current design each replaces, and the current designs read with it), and whether they still say what was offered. **Read the
design files** shows each as it was offered. Once the design files, or those of its WHAT where it has one, differ, only **Request changes** and **Abort task** apply.

**What changed comes first.** A WHAT or HOW card leads with what you need to decide, not with what you already know. A new artifact is a concise outline of what was written. An existing one shows the change against the current
specification or design it replaces. A proposal revised after **Request changes** shows what changed since the proposal you last decided, with the change against current truth after it as context. A HOW that designs several
capabilities has one section for each capability, never merged. This is the controller's own review (the one `aw status` and `aw spec show --changes` print), laid out; it is a view only. Approving binds the complete files and what they
were made against, and **Read the specification files** or **Read the design files** shows any of them whole.

The ACCEPT card shows the approved WHAT and HOW the same way, and refuses to accept once their files differ. Approving a HOW or answering a question is refused for the same reason, and
nothing is recorded ([concepts.md](concepts.md#when-an-approved-what-stops-being-current)).

An approval carries the exact task, gate, semantic revision, binding and content hash that the cockpit showed. If anything changed meanwhile, the controller refuses the decision and the
cockpit refreshes. Free text is never an approval. Every button shows a pending state, waits for the controller's reply and then refreshes; nothing is shown optimistically.

For a task with an approved WHAT or HOW, the ACCEPT card says [what accepting will do](concepts.md#finalization-what-accept-does-to-the-specifications) (**On ACCEPT**): which current specifications
are created or replaced, where the change is archived, and whatever blocks it. If you accept, the controller does exactly that or refuses. Once your ACCEPT is recorded the card asks nothing again:
until the task completes it reads **Accepted — finalizing**. If recovery cannot go on without you it reads **Accepted — recovery needs you** with the file or the reason, or, when the record names no
task, **Accepted — not completed; specification recovery is blocked**.

When the agent [concluded that no project change is required](concepts.md#when-nothing-changes), the task and its ACCEPT card say **No project change required**, with the reason and the
evidence, in place of an implementation. You accept or send it back like any result; the cockpit has no button that declares it.

## A task's roles

A task's **Roles** card names the execution strategy and, for each role, the selected profile and what became of it: for example *Current*, *Active*, *Resting*, *Not started*, *Not required* or
*Not used (Primary only)*, with **Go to agent** where there is one (session identifiers are under diagnostics). A selected profile with no session has started nothing. *Current* marks the role the workflow belongs to now, the one *Now* names, and claims no process; *Active* is for a current role whose process is live, or whose agent Herdr shows working. Every other role is resting, not started or not needed. The cockpit shows no copy of a conversation: read
it in the agent's terminal.

**Change … profile** is offered for a Worker, Reviewer or Prover that never started and that the task can still use, while nobody is working on the task (blocked, or waiting for you with no agent live). It records another profile for that
role of that task only: project defaults stay as they are and nothing is resumed. When a task is blocked because the selected Worker could not be started, the button is on the recovery
card; change the profile, then press **Resume workflow**. The Primary, and any role that has started, keep their profile
([configuration.md](configuration.md#changing-a-tasks-bindings)); if a role started in the meantime, the change is refused and the cockpit says why.

## Agents in the task's tab

A task started from its project's space runs its agents in a tab of that space, named `AW: <objective>`, with a pane for each conversation that has started: `AW Primary`, and `AW Worker`,
`AW Reviewer` or `AW Prover` once the task needs one.
They are ordinary Herdr agents: they appear in the Agents list, you can watch them and type to them, and the task's **Roles** card has **Go to agent**. The cockpit names new tabs and panes
while it is open, and keeps a name you set.

* **Typing to an agent is not a decision.** It never approves a gate or changes the workflow, and between stages an agent has no workflow tools. The controller verifies the working tree
  whatever was typed.
* **Panes stay.** An agent that has finished stays until you close its pane. When its conversation resumes, its resting pane is replaced by a new one that continues the same
  conversation. If it is working or waiting for you at that moment, nothing is started: let it finish or close the pane, then **Resume workflow**. The controller also waits while the agent works on
  something you gave it before it sends the next prompt.
* **Where they appear** is set when work starts or a decision resumes it from the project's space. A decision made from elsewhere leaves them where they were.
* **Environment.** A shown agent runs with the environment of your Herdr core, with the search path `aw` checked and without the identity of any other Claude Code session. Herdr must be
  running; if it is not, the task stops and says so.

A task never shown, such as one started with `aw run`, runs in an isolated Herdr session of its own. Its card has **Open the agent's session** (the same as `aw attach <run-id>`), and its
agent ends with the work.

## The task screen

A task opens on a short title (the whole task is under **Show the full task**) and three views: **Current**, **Work** and **History**. Nothing here decides anything; every line is the controller's
own state, worded for a person, and every action is the button it always was.

* **Current** answers four questions. A blocked specification recovery leads: that your ACCEPT stands where it was given, that the current specification files are not authoritative, the
  conflicting file and what to do. What needs you comes first: a decision, a recovery or a missing profile, each saying what is asked, why, and what it applies to. **Why is the workflow
  here?** lists the facts that produced the position (for example *WHAT approved*, *Implementation authorized*, *Verification passed*, *Awaiting your approval for the HOW*), taken from the read
  model, not written by an agent. **Authoritative now** shows the approved WHAT and HOW with their files and whether each is current, stale (its files changed, or the approval no longer
  applies) or only proposed, with **Read the specification files** or **Read the design files** to open them, then the implementation and the Verification, Review and Proof summaries.
  Once you have accepted a task and it is completed, the files listed there are the current ones its approval was promoted into, under `openspec/specs/`. What was approved, whose change is
  archived by then, is listed apart as provenance, and **Read the approved specification files** or **Read the approved design files** opens it.
  A cancelled task's card is titled **As the task ended**: what you approved in it reads **Approved — not promoted**, since nothing became the project's without your ACCEPT, and its files
  are listed and readable as provenance only.
  While a specification finalization is unfinished, whether it recovers by itself or is blocked, the card is titled **Binding now**: what you approved reads **Approved — still binding**,
  files that cannot be read until then make no approval stale, and no file on disk is called authoritative or the current design. A recovery the controller finishes by itself is stated
  quietly. An approval that was superseded, or whose files were read and differ, is still stale.
  Standing findings follow. On Work and History a waiting decision is pointed at, so it is never buried.
* **Proof** is told in the controller's three stops: *PROOF STILL FAILING*, *PROOF INCONCLUSIVE — REPAIR OPPORTUNITY PENDING* (resume the workflow to give the agent its one opportunity) and
  *PROOF INCONCLUSIVE — EVIDENCE REQUIRED* (the opportunity was used; evidence is needed, not code). While the agent is still working on a failed or inconclusive proof it reads *Failed* or
  *Inconclusive* instead.
* **Work** shows who has the task now, what they may change, the delegation, the roles (see below) and the evidence: implementation, verification checks, Review rounds and the Proof Contract.
* **History** lists what changed, newest first: task amendments, WHAT and HOW proposals, approvals and invalidations, implementation revisions, verification runs, reviews, proofs, a block and the
  final ACCEPT. Each entry is marked *Current*, *Stale* or *Pending* where that applies; older entries carry no mark. It shows a few entries and **Show earlier** adds more.

**Show diagnostics** opens, closed by default, the technical identity: ids, hashes, fingerprints, sessions, configuration and read-model metadata, and the **agent context**.

## The agent context

Under diagnostics, **Agent context** shows on request the [durable task context](architecture.md#the-durable-task-context): the pages the task's agents are given and can read back. They are
written to the agents, so they hold instructions for an agent; the cockpit shows them as a record and not as guidance for you. The page that says where the task stands loads first;
**Load the changes** and **Load the current work** load the others, and **Load older** or **Show more** the next page of one. Pages are shown whole, so nothing is shortened however long the
history is. If the task changes while they are open, the card says so; hide it and load it again. Work that changed while you read through it is loaded again from its start.

## Native prompts

Workflow gates are decided in the cockpit. A prompt the **agent** raises (a tool permission, "trust this folder", a login) is a *native prompt*: the task card says so and shows what the agent
reports, and you answer it in the agent's own terminal. AgenticWorkflow never answers, allows or denies it, and the two kinds of waiting are visibly distinct.

An agent can need you while it is still starting. When someone is attending, the session is kept and the task waits, then continues when the agent reports it is ready; unattended, the start
fails with a clear reason. Claude Code reports such a prompt as blocked. Pi's project-trust prompt emits no status, so after a quiet period the cockpit says the agent may be waiting for you
(see [pi.md](pi.md)).

## Missing bindings

If a task needs a role that has no profile selected (the agent asked for a review and no Reviewer is selected), it stops and the card lists the role, why it is needed, and the compatible profiles. Choose
one explicitly with **Use this**, then **Resume workflow**. Nothing is selected automatically and no other role's profile is reused.

## Recovery

The cockpit offers only the actions the controller reports as legal:

* **Resume workflow** retries work a failure interrupted, in the same conversation (no new decision). The agent is told to continue from the current revision.
* While a task is blocked, nothing typed to its agent is recorded. When the agent is still shown and its turn ended, the card says **Agent turn finished without a workflow status signal.
  Workflow remains blocked.** and offers **Resume workflow**.
* **The Worker could not be started.** Make its profile usable on this machine, or [change the Worker's profile](#a-tasks-roles) if no Worker session ever started, then **Resume workflow**.
* **Abort task** cancels a task that cannot continue, or stops one at a gate without deciding it.
* An accepted task has no button to retry or abort. If its finalization is interrupted, the cockpit says that your ACCEPT is recorded and the task is not completed yet, and the controller retries by
  itself until it succeeds; a conflict is resolved
  [outside the cockpit](concepts.md#recovering-an-interrupted-finalization), and `aw continue <run-id>` then completes the task.
* While a recovery is blocked, the decisions, **Resume workflow** and **Abort task** of the project's tasks are disabled with the reason: the controller would refuse them.
* While a recovery needs no one, a pending WHAT, HOW or ACCEPT whose specification files cannot be read until then is disabled as temporarily unavailable. Nothing is asked of you: the
  decision becomes available again by itself.
* **Send answer** is disabled, with the reason, when the approved WHAT or HOW no longer matches the project files: the controller would refuse the answer. Restore the files, or abort and start the
  task again.
* If the controller restarted, interrupted tasks are reconciled before it serves the cockpit. A task whose agent was waiting on a native prompt when the controller died cannot be resumed
  (that session ended with it) and offers **Abort** only.

## The controller starts by itself

Every cockpit action is a short-lived `aw ctl …` call, which starts the controller if none is running. When it cannot, the cockpit explains in words: the controller could not start, speaks an
incompatible protocol, cannot supervise durably, or `aw` was not found. It never runs anything itself as a fallback. An update (`install.ps1`) stops an idle controller itself.

How the cockpit and the controller fit together is in [architecture.md](architecture.md); working on the cockpit's source is in [CONTRIBUTING.md](../CONTRIBUTING.md).
