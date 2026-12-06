# Concepts

AgenticWorkflow runs a coding agent (Claude Code or Pi) through a **human-gated, adaptive workflow**. The agent supplies the intelligence; the **controller** supplies the authority: it
records decisions, runs the verification itself, and is the only thing that can complete a task. This page explains the ideas you need to use and maintain it.

## Stages

A task moves through some or all of these stages. Only IMPLEMENT and VERIFY always happen.

| Stage | What happens | Who decides |
|---|---|---|
| **CLARIFY** | An agent asks one question it cannot resolve from the repository. The task waits. | You answer. Answering approves nothing. |
| **WHAT** | The Primary writes the requirements as [files in your project](#the-what-as-project-files) and proposes them, with the decisions that are yours to take. | You approve, request changes, or abort. |
| **HOW** | The Primary writes the technical design as [a file in your project](#the-how-as-project-files) and proposes it, with the technical decisions that are yours to take. | You approve, request changes, or abort. |
| **IMPLEMENT** | The Primary, or a Worker it delegated to ([execution strategy](#execution-strategy)), changes the workspace in its native session, within the task's [scope](#verification-and-evidence). | The agent, within its tool policy. VERIFY judges the changes against the scope. |
| **VERIFY** | The controller runs the configured checks (build, tests, …) against the working tree. A failure sends the agent a repair turn, up to `maxTurns`. A project left [unchanged](#when-nothing-changes) needs the agent's explicit conclusion first. | The controller. The agent's own claim of success is never evidence. |
| **REVIEW** | A *fresh* reviewer session inspects the implementation and submits one structured report: pass, or changes required with findings. | A reviewer bound to its own profile. |
| **PROVE** | The Primary writes a *Proof Contract* (1–8 claims, each tied to evidence: a verification check, a current review pass, a stated observation, or a named file to inspect). A fresh prover judges every claim, running what the claim needs. | A prover bound to its own profile. |
| **ACCEPT** | The result waits for your decision. A task has this stage when the project or the task asks for it, and always when accepting is what [finalizes its specifications](#finalization-what-accept-does-to-the-specifications). Without it the controller completes work that passed verification itself. | You accept, request changes, or abort. |

A reviewer or prover is given authoritative state and the diff-relevant facts, never a transcript. A review or proof pass is never an ACCEPT.

Reviewer and prover are **non-implementing assurance roles**. They may execute project-native verification (tests, builds, the application and its logs or diagnostics), but may not modify the
candidate implementation. Their file-editing tools are denied, and AgenticWorkflow verifies the candidate workspace after their session, however it ended: a change to anything Git does not
ignore blocks the task, and nothing they reported is recorded. A workspace that no longer is the candidate that was verified is neither judged nor taken as a new starting point: restore the
verified files and continue, or abort.

## Adaptive composition

The stages after CLARIFY are not a fixed pipeline. A stage becomes **required** in one of two ways:

* **You require it**, when starting the task (`--require what,how,review,prove` on `aw run`, the *Require* options in the cockpit) or through the project's `acceptance` setting for ACCEPT.
* **The agent asks for it**, with a typed signal: `request_review`, `request_prove`, or `report_reclassification`, which is how it asks for a WHAT or a HOW.

Rigor is only ever added. A stage that became required stays required for that task; nothing de-escalates automatically. Requiring one stage does not require another: a WHAT and a
[HOW](#the-how-as-project-files) are separate stages, and where a task has both, the WHAT comes first.

## When a proof does not pass

* **FAIL** means the prover found concrete evidence that a claim does not hold. The Primary repairs it in its original conversation, the change is verified, and a fresh prover proves the result. If the Primary leaves the candidate unchanged it disputes the verdict: exactly one fresh prover re-checks the unchanged candidate. A PASS then continues the run; a second FAIL ends it with the findings (exit 29), not another round.
* **INCONCLUSIVE** means the claim could not be established, which is not by itself a defect. The Primary gets one opportunity to make it establishable (for example a test or observability), and is told to leave the project unchanged if no justified change exists. If it changes the candidate, verification and a fresh prover follow as usual. If the turn limit comes before that opportunity, the run is BLOCKED as **PROOF INCONCLUSIVE - REPAIR OPPORTUNITY PENDING** (also exit 39), evidence is not yet claimed to be required, and `aw continue` gives the Primary the opportunity. If the Primary leaves the candidate unchanged, the run is BLOCKED as **PROOF INCONCLUSIVE - EVIDENCE REQUIRED** (exit 39) with the per-claim reasons kept in the proof. Once the evidence or condition is available, `aw continue` runs a fresh prover over the same candidate and Proof Contract; it is refused if the workspace is no longer that candidate. Only that explicit continue means the evidence is available; recovering an interrupted run never does, and re-derives the block from the recorded history instead.
* Neither is ever treated as a pass, and both rules are read from the recorded proofs, so a restart or `aw continue` does not reset them.

## What a proof cites

A proof cites evidence by reference, never by describing it or by counting:

| Reference | What it names | Who creates it |
|---|---|---|
| `verification:<check>` | A configured check that passed on the verified candidate | The controller |
| `review:<id>` | The current passing review | The controller |
| `command:ev-…` | One command the prover ran, with its output | Recorded as the command ends; the reference is returned to the prover with the result |
| `file:ev-…` | One file the prover observed, with its exact content | The prover's `observe_file` tool, which returns the content with the reference |

* The ids are minted where the observation is recorded. A command that was refused or never ran has none, so nothing else's reference depends on it.
* A reference is accepted only when it names an observation recorded in that prover's own session, over the candidate being proven. An unknown or malformed reference, another kind's, one from
  an earlier proof or from another candidate is refused; the prover gets one correction, with the references it can cite.
* The proof keeps each cited observation: for a command its text, the output (the first and last 2000 characters of a long one) and the SHA-256 and length of the whole; for a file its path,
  exact content, SHA-256 and size. `aw status` and the cockpit show what each reference resolves to, whatever happens to the files afterwards.
* `observe_file` reads one UTF-8 text file inside the workspace, at most 64 KiB (256 KiB of cited files per proof). It follows no link or junction and reads nothing of `.git`. What it
  cannot capture it refuses; the prover can show a part with a command and cite that.
* A contract can require a particular file (`file:<path>`) as well as an observation of the prover's choosing.
* The guarantee is that the evidence cited is exactly the observation the prover chose. Whether that observation establishes the claim is the prover's judgment.

## Proof Contract first

While a task requires PROVE and has no Proof Contract for its current semantic revision, nothing is implemented:

* The Primary's session is **locked**. It can read, search, run one plain command at a time ([supported Git inspection](configuration.md#git-in-agent-sessions), or a configured check exactly as written) and use the workflow tools,
  `request_prove` among them. Its file tools may also write its [specification files](#who-writes-which-files), where those rules allow it. Every other tool is refused before it runs, whatever the
  harness's permission settings say, and approving a native prompt does not change that. Nothing can be delegated.
* Binding the contract unlocks the session and the same conversation carries on. That turn does not count against `maxTurns` (once per semantic revision).
* The controller also checks the workspace after a locked turn: if anything else changed, the task is blocked. Nothing is reverted.
* A configured check is a command you approved, so a locked session may run it; it executes your project's build or test code, and outputs Git ignores are not counted as changes.
* PROVE can become required after work began, and a contract belongs to one semantic revision. In both cases the work is kept, and further changes wait for a contract for the current one.

A runtime that cannot lock a session is refused for such a task, and a session whose hooks or extension do not run is ended before it is given any work
([the tool guard](claude-code.md#the-tool-guard)).

## The WHAT as project files

When a task has a WHAT stage (you require it, or the Primary reports that a person must decide what is required), the requirement is kept in your project as ordinary files, in the OpenSpec
project layout:

```text
openspec/
  specs/<capability>/spec.md        current truth: what the project is accepted to do (the WHAT)
  specs/<capability>/design.md      current design of a capability, where it has one (the HOW)
  changes/aw-<run id>/              this task's change
    proposal.md                     why, and what changes
    specs/<capability>/spec.md      the WHAT: added, modified and removed requirements of a capability
    specs/<capability>/design.md    the HOW: this task's design of that capability, for each capability it designs
    .openspec.yaml                  optional metadata
    tasks.md                        optional work list
```

A task with neither a WHAT nor a HOW stage needs none of this: no directory is created for it, no gate opens, and `openspec/`, if your project has one, is treated like any other part of the project. The
change's name is derived from the task's id, so it is the same whenever it is needed, but the name alone grants and observes nothing. AgenticWorkflow reads the files itself; it does not need
or run the OpenSpec command line.

A task gets its WHAT stage when you require it at the start, or when the Primary reports with `report_reclassification` that a person must decide the requirement first. From the next turn
the Primary is told where to write and may write there; a `propose_what` sent before that records nothing, and the agent is told how to ask. Once a task has a WHAT stage it keeps it. A task
with only a [HOW stage](#the-how-as-project-files) uses the change's `specs/<capability>/design.md` files and needs no proposal or specification.

The **effective WHAT** is the relevant current truth read together with the change. The Primary writes the change's files, then proposes them: which current specifications the change is
relative to (none for a new capability), a short summary, and the **decisions** that are yours to take, each naming the file that states it. Only that decision surface is bounded (at most
12 decisions and 6000 characters in all); AgenticWorkflow sets no size limit on the files, and one gate binds at most 256 of them. A proposal needs the change's `proposal.md` and at least one change specification.

### What a WHAT gate approves

The gate binds an exact set of files: the change's proposal, every one of its specifications and its metadata, whether or not the agent names them, and the current specifications it
declared. Designs (`specs/<capability>/design.md`) and `tasks.md` are never part of it. The controller records each file's path, role and digests and one identity for the set, keeps an exact copy of every file in the
task's folder outside the repository, and opens the gate only if the files held still while it did so.

The summary and decisions are an index; **the files are the requirement**. Read them before you approve: in your editor, in the cockpit, or with
[`aw spec show`](cli.md#reading-a-what-or-a-how), which prints exactly what was offered even after the project files changed. An approval is refused, and nothing is recorded, if the files no longer
say what the gate offered or the kept copy cannot be read. Restore them, or request changes so that the WHAT is proposed again.

Each of these files may hold up to 4 MiB, and all the specification files read at once up to 32 MiB. These are limits on memory, far above what a requirement needs, not on how much you may
specify; a larger file is refused by name.

### When an approved WHAT stops being current

An approval stands while its files say what you approved. Line endings do not count (`CRLF` and a lone `CR` read as `LF`); any other difference in one of the files does, and so does a
proposal, specification or metadata file added to the change. Designs, `tasks.md`, other changes and current specifications the proposal did not declare are not compared.

The controller compares the files before anything relies on the approval: when work resumes, before a further turn, before a Worker, reviewer or prover starts, and before completion. If
they differ, the WHAT is reopened as by a [reclassification](#semantic-revisions-and-currentness): the approval stays in the history as invalidated, the HOW, implementation and verification
that rested on it become stale, and the Primary proposes the WHAT again for your approval. A result judged against the old files cannot be accepted. Nothing is moved to the new files
without you. If the files cannot be read, nothing relies on the approval and the task stops. `aw status` and the cockpit say whether the files of a waiting or approved WHAT are as they
were, while the task is not over.

A decision that rests on the approved WHAT is not recorded while its files differ or cannot be read: approving a HOW, answering a question and accepting the result are refused, and the gate
stays open. Restore the files to decide it. For a HOW or a result you can instead request changes, which reopens the WHAT; a question can otherwise only be left by aborting the task. The same
holds for answering a question and accepting a result under an [approved HOW](#when-an-approved-how-stops-being-current).

### Who writes which files

On a task with a WHAT or a HOW stage. Each approval freezes its own files, whether or not the task has the other stage:

| Files | Who may write them |
|---|---|
| `openspec/specs/**` (current truth and current designs) | no agent, implementation included |
| the change's `proposal.md`, specifications and `.openspec.yaml` | the Primary, and during implementation also the Worker; no agent once the WHAT is approved |
| the change's `specs/<capability>/design.md` files | the Primary, and during implementation also the Worker, as working notes; no agent once the HOW is approved |
| the change's `tasks.md` | the Primary and the Worker; it is working state and no approval covers it |

While a required stage is not approved, nothing is implemented and only the Primary writes. Reviewers and provers never write. While new evidence holds a task at the HOW stage, the
implementation stays as it was reported: the Primary writes only the change's files that no approval covers, until the HOW is approved again. Neither a design nor `tasks.md` can change what is required, and `tasks.md` cannot change an approved design: an agent that finds the requirement or the
design wrong reports it, and that stage is reopened. A turn that changes a file it may not is blocked, and nothing is reverted
([how this is enforced](architecture.md#write-authority-and-specification-artifacts)). This holds for a turn that was interrupted too: when the task is resumed, the controller first compares
current truth and the approved files with what that turn started from, and blocks the task instead of continuing if they changed. It cannot tell who changed them, so an edit you made to
those files between the interruption and the resumption blocks the task in the same way.

With neither stage none of these rules apply: files under `openspec/` are ordinary project files. A requirement that has to change there with your approval is a reason to ask for a WHAT.

Writing these files is planning, not implementation: a task whose project is otherwise unchanged still needs the [no-change conclusion](#when-nothing-changes), and the change's files do not
count against the writable [scope](#verification-and-evidence) (protected paths stay protected). They are project files: commit them if you want to keep them. Only your ACCEPT
changes current truth, and then the controller does it ([finalization](#finalization-what-accept-does-to-the-specifications)).

The Worker, the reviewer, the prover and a resumed or fresh Primary are given the change, the identity of the approved set and the paths to read, not the text.

## The HOW as project files

The HOW is the technical design: architecture, responsibilities and boundaries, the data and control flow that matter, compatibility, implementation strategy where it matters, and the
trade-offs. It is not the work list. A task has a HOW stage when you require it (`--require how`), or when the Primary reports with `report_reclassification` that the design is a person's
call. **`spec.md` is the WHAT and `design.md` is the HOW.** A HOW does not need a WHAT, and none is created for it: the capability a design belongs to is the directory it is written in. A design
is made against the task's intent as it stands: where the task also has a WHAT stage, the WHAT is written and approved first and the design is made against that exact approval; otherwise it
answers the intent of the current semantic revision, and an agent that finds the requirements open or wrong reports that a WHAT is needed instead of deciding them in the design. A task
without a HOW stage goes straight to implementation, after its WHAT if it has one: a design in the change or a `propose_how` sent without the stage opens no gate and approves nothing.

```text
openspec/
  specs/<capability>/design.md                          current design of a capability, where it has one
  changes/aw-<run id>/specs/<capability>/design.md      this task's proposed design of that capability
```

A design is capability-scoped. A task that designs several capabilities writes one design file for each, and a task with both stages does not have to design every capability its WHAT
touches. A capability with no current design, or with no specification at all, is a valid target: the design then creates its current design. A HOW with no capability-scoped design (an empty
change, or a `design.md` directly in the change, which names no capability) is rejected before any gate opens, and the same agent repairs it in the ordinary repair flow.

The Primary reads the approved WHAT, where there is one, and the current designs that matter, writes the change's capability designs and proposes them: the current designs of other
capabilities it only **depends on**, a short summary and the **technical decisions** that are yours to take, each naming the design file that states it. A new design is presented by its content,
so the summary and decisions carry what the design adds. The decision surface has the same bounds as the WHAT's, and the files the same [limits](#what-a-what-gate-approves). Current designs are
read-only to agents. AgenticWorkflow never writes a change's design into them while the work is going on.

### What a HOW gate approves

The gate binds the designs, what each is based on, and what they were made against:

* the semantic revision whose intent it answers and, where the task has a WHAT stage, the approved WHAT itself: its gate, its semantic revision and the identity of its files;
* every capability design of the change, each a target. At least one must exist and not be empty;
* the current design of each target, where it has one, as the base the new design replaces. This is bound whether or not the agent names it, so that a design is promoted over exactly the one it was written against;
* every further current design the agent declared as a dependency (`base_designs`). Each must be an existing `specs/<capability>/design.md` of a capability the change does not design. It is read-only: checked for drift, never promoted. The current design of a
  capability that only the WHAT touches is not bound for the HOW unless it is declared.

Nothing else takes part: not `tasks.md`, not another change, not a current design nobody declared. As for a WHAT, the controller reads the files and computes the identities itself, keeps an
exact copy of each, and opens the gate only if the files, those of a WHAT included, held still while it did so. The identity of the set covers every file's role, path and digest.

Both stages are authored before their gate opens, and the gate is a review surface, not a repeat of the files. A **new** artifact is presented concisely and completely enough to decide on, from the summary,
the decisions and an outline. An artifact that **exists** puts the change against current truth first: a WHAT as its requirement delta (added, modified and removed requirements against the current
specification), a HOW as a line diff of each capability design against the current design it replaces. A **revised** proposal puts what changed since the proposal you last decided first. The full exact
artifacts stay available ([`aw spec show --changes`](cli.md#reading-a-what-or-a-how) prints only what changed; `--artifact` and `--all` print the files whole), and approving binds the complete artifacts
and what they were made against, never the abbreviated view. An approval is refused, and nothing is recorded, if the design files or the files of its WHAT differ or cannot be read, or if a kept copy
cannot be read. Restore them, or request changes so that it is proposed again.

### When an approved HOW stops being current

* **What it was made against no longer stands.** A WHAT that is reopened, changed or proposed again takes the design with it, even when the design did not move. That includes a design made
  without a WHAT, once a WHAT is called for. Approving that WHAT never brings an earlier design back: a new one is proposed. A later semantic revision of another kind, such as an answer or
  requested changes to a result, leaves an approved design in force.
* **Its files differ.** The same comparison as for the [WHAT](#when-an-approved-what-stops-being-current) is made at the same moments: line endings do not count, any other difference in one
  of the bound files does, and so does a current design that appears for a capability the HOW designed as new. A dependency that changed counts too. `tasks.md` and current designs outside the set do not.

A design whose files differ is reopened, with any WHAT left standing, and the Primary proposes it again; nobody works on it meanwhile, and a result judged under it cannot be accepted. To
change an approved design during the work, the agent reports it, which invalidates the approval before a design may be written again. Verification, review and proof belong to one semantic
revision, so work under a newly approved design is judged again.

Agents that work on the task, review it or prove it are given the change, the identity of the approved design, what it was made against (the approved WHAT, or else the semantic revision) and
the paths to read, not the text. Designs have no merge language: when the work shows that an approved design conflicts with the architecture, the agent stops and reports it rather than reconciling the two.

## Finalization: what ACCEPT does to the specifications

On a task with an approved WHAT or HOW, ACCEPT is also the decision to make the change the project's current truth. **That ACCEPT is a human decision even when the project is configured
without acceptance**: only a task that finalizes nothing completes on its own. The configured acceptance is not rewritten; the effective requirement is derived from the approved artifacts, and
`aw status`, the cockpit and the report say that the ACCEPT is required for that reason. Accepting does exactly one thing to the specification workspace, and `aw status`
and the cockpit tell you what before you decide ("On ACCEPT"): the controller, never an agent, promotes the accepted files into `openspec/specs/**` and archives the change.

* **WHAT.** The accepted *effective* WHAT becomes the current specification of each capability the change names: the current specification the change was written against, with the change's
  `## ADDED`, `## MODIFIED` and `## REMOVED Requirements` applied (a requirement is named by its `### Requirement:` heading; everything the delta does not name is kept as it is). A new capability is created
  from its added requirements. The change's specification is a delta and is never copied as it is.
* **HOW.** Each approved capability design becomes the current `openspec/specs/<capability>/design.md` of its own capability, as the exact approved content: no model call, no merge, no copy into
  another capability, and no design made up for a capability the HOW did not design. A new design creates the current design. A task without a HOW promotes no design and leaves every current design as it
  is; a task without a WHAT creates no specification; a read-only dependency is never promoted. A current design that changed since the approval stops the acceptance.
* **Renames.** `RENAMED` is not supported in a delta. A requirement that changes its name is a `## REMOVED` of the old one plus an `## ADDED` of the new one.
* **Provenance.** `proposal.md`, `tasks.md`, `.openspec.yaml` and the change's own specification and design files are not current truth. They move, unchanged, with the whole change to
  `openspec/changes/archive/<change>/`, together with `.aw-finalization.json` (which task and gate accepted it, and the digests of what was promoted). Every capability design of the HOW stays with it as provenance. The archive
  takes part in nothing afterwards, neither as an active change nor as current truth: the next task's effective WHAT and HOW are relative to the promoted specifications.
* **Nothing else.** A task with no WHAT or HOW stage has no change: accepting it creates and moves no file. Current specifications the change does not name are not touched.

The preview lists the WHAT and the HOW entries to create or replace (the HOW per capability), the archive location, what stays untouched, whatever blocks it and whether the ACCEPT is escalated, and writes
no file. Its fingerprint is a SHA-256 of the exact before and after of every file. **`aw accept --finalization <fingerprint>` is required** whenever there is a finalization (the cockpit and the controller
supply the one they showed): an acceptance without it, or with a fingerprint that is not the current preview, is refused with nothing recorded and nothing changed, and tells you to use the current one.
An acceptance of a task that finalizes nothing needs none. Independently, accepting is refused, with nothing recorded and nothing changed, when it cannot be done safely: an approved file no longer says what was
approved; a current specification or design the approval was not written against already exists; the change's delta does not apply to the current specification (it modifies or removes a
requirement that is not there, or adds one that is); the archive location is taken; or a file cannot be written. Nothing is rebased, merged or overwritten, and no agent is asked to resolve it:
the ACCEPT gate stays open and the person requests changes (which starts a new approval cycle) or aborts.

### How an acceptance is carried out

Accepting is ordered so that the project is never left half-finalized:

1. The controller keeps the exact accepted result in the run's folder outside the project, and records under the state root that a finalization of this project is pending.
2. Your ACCEPT of that exact finalization is recorded in the run's own history. That history is the authority for your decision; the pending record only guards the project and names the run.
3. Only then do the current specifications change: the files are promoted, the change is archived and the result is verified.
4. Last, the task is completed, and the pending record and the kept result are removed.

**ACCEPT and COMPLETED are two separate facts.** ACCEPT authorizes the finalization and stands from the moment it is recorded: nothing can revoke it, and request changes and abort are no longer offered
for that gate. Whatever happens afterwards, a cancellation or an unexpected failure included, your ACCEPT is never reported as refused or unrecorded: if the finalization does not finish, `aw accept` and
the cockpit say that the ACCEPT is recorded and the task is not completed yet (exit 40), and an unexpected failure is named as one. COMPLETED says the finalization finished. Between the two the task is accepted and not completed, and `aw status` and the cockpit say so ("Accepted — finalizing") instead of asking
for the ACCEPT again. A task that was accepted and completed is final: accepting it again is refused.

### Recovering an interrupted finalization

Recovery is decided by the run's history, and after an ACCEPT it only moves forward:

* **No ACCEPT was recorded.** Nothing in the project changed; the preparation is discarded.
* **ACCEPT was recorded.** Exactly the accepted result is completed (work already done is recognized), verified, and the task completed. No agent is involved and nothing is decided again.
* **The task is already completed.** Only the leftover record is removed. The project files are not touched again, whatever they hold by then.

**An interruption that needs no one is recovered by the controller by itself**, for example when another program held a file for a moment. While it runs, the controller retries: after 1 second, then
after twice the previous delay, never more than 30 seconds apart, and for as long as it takes. No agent is involved, and you are not asked for anything. It also recovers when it starts, and so does the
next `run`, `continue`, `approve`, `answer`, `accept`, `request-changes` or `abort` in that project, before it does anything else, so no task ever starts from the old or a half-promoted specification.
Without a running controller (commands run with `--direct`), those commands and the next controller start are what recover. Until then the specification files are not read as current: `aw status` names the owning run and repairs nothing. An approved WHAT or HOW keeps binding meanwhile: files that cannot be read because of the recovery make no approval stale.

**When recovery cannot continue safely it stops, changes nothing further and needs you.** Automatic retries then stop: repair what is named, and run `aw continue <run-id>` (a controller start
tries again too). The task, the task list and the cockpit's count of what needs you say so, and `aw status` names the reason:

| Reason | What to do |
|---|---|
| A file holds neither the accepted content nor the one it replaces (someone edited it) | Put back one of the two, then `aw continue <run-id>`. |
| The kept accepted result, or the record of the pending finalization, is missing or damaged | Restore it from where the refusal names it. The accepted content is never reconstructed or guessed, and AgenticWorkflow has no command that overrides or abandons an accepted finalization. Deleting the pending record is not a way out: an accepted run would stay accepted and not completed. If the material cannot be restored, recovery stays safely blocked and needs manual recovery outside the currently supported product path. A record that cannot be read names no run: it is shown as the project's recovery and attributed to no task. |
| The owning run can no longer be read | Make the run readable again. |

Until it is resolved, no other task of that project starts, is decided, resumed or aborted. Retrying is safe: nothing is discarded, overwritten or completed from material that cannot be verified.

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

* A decision against an older revision, or content that changed since you saw it, is refused ("stale"); the cockpit refreshes. For a WHAT or a HOW that content includes
  [its files](#when-an-approved-what-stops-being-current).
* **Reclassification:** when the agent finds concrete new evidence that an approved stage is wrong, it reports it. The approval becomes *invalidated* (still visible in the history, never
  rewritten), the dependent HOW, implementation and verification become stale, the workspace is kept as provisional work, and the same conversation proposes a revised stage. A stale verification
  can never complete a task. Reconsidering the WHAT always invalidates an approved HOW. The controller does the same when the files of an approved WHAT or HOW change. Evidence can also make a
  stage required that nothing had approved: then no approval of it is invalidated, and the stage is proposed for the first time.
* **Conversations are disposable.** What people decided and added is part of the task, and the state of the work is recorded with it. An agent is told what is new and reads the rest from
  the [durable task context](architecture.md#the-durable-task-context): `current` and `history` for what the task means, `work` for its assignment, what it may change and the evidence it
  works from. Every managed session is given that read-only reader. Nothing a conversation remembers is authority, so nothing detects compaction or tracks what was delivered. You can read
  the same with [`aw context`](cli.md#reading-a-tasks-context) or in the cockpit, however long it has grown.
* The task view always says why work moved backward or is blocked: a failed check, review findings that must be addressed, a proof claim that failed, or a reclassification.

## Roles, profiles and bindings

| Role | What it is |
|---|---|
| **Primary** (`primary`) | The task's own agent. Its session starts first and receives the task. It understands the task, proposes WHAT and HOW, asks for REVIEW and PROVE and, by default, does the work. |
| **Worker** (`worker`) | A separate, writable execution agent. It exists only once execution is delegated to it. |
| **Reviewer** (`reviewer`) | An independent session that reviews the implementation without changing it. |
| **Prover** (`prover`) | An independent session that judges the claims of a proof without changing the implementation. |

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
| `delegate_execution` | A Worker, in a conversation separate from the Primary's even when both use the same profile. The Primary understands the task, obtains the approvals it needs and delegates; it writes nothing, except the files of its [change](#the-what-as-project-files) once the task has a WHAT or HOW stage. A trivial task gets the smallest possible delegation and no extra stages. The start is refused unless a Worker is selected. A Primary that changes the workspace, or never delegates, blocks the task. |

### Delegation

* The controller stops the Primary's session, starts the Worker and then records the delegation: the semantic revision, the Primary's and Worker's profiles, the brief, a reason (a category and
  a sentence) and whether the Primary chose it or your strategy required it. The Worker receives its work only after that.
* Delegating asks for no formal proof of its own. A task that requires PROVE for another reason is not delegated before its Proof Contract exists.
* The Worker receives its own [context packet](architecture.md#what-an-agent-is-told-context-packets): the task as given and where it stands, what was approved (the WHAT and the HOW as the
  files to read), the proof obligations, the state of the workspace, the brief and any open review or proof findings, with the project's scope and rules. It receives no transcript of the
  Primary and no copy of the task's history, which it reads from the [task context](architecture.md#the-durable-task-context). A Worker resumed for a further delegation after the task changed
  is also given the change recorded last, and where to read on from.
* **One agent writes at a time.** The Worker implements and repairs its own work (a failed check, review findings, ordinary difficulty). It can ask a question, report new evidence or hand the
  work back. It cannot propose or approve stages.
* A Worker may **recommend REVIEW**. The recommendation approves nothing: the controller records why REVIEW was added and, after verification, starts a fresh reviewer.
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
  does not see ignored files (`.aw`, and on a task with a WHAT or HOW stage the [specification files](#the-what-as-project-files), excepted), files outside the repository, or what changes inside `.git` without moving `HEAD`. A Git submodule is observed only as a whole: once it counts as
  changed, further changes inside it are not distinguished, and untracked files alone do not make it count as changed.
* Completion needs passing controller checks and a current verification of the final working tree.
* A `custom` project may define no check. Its verification is then *unavailable*, never passed, and only your ACCEPT can complete a task
  ([configuration.md](configuration.md#no-predefined-checks)).

## Recovery at a high level

State is durable, so a task can always be inspected. A task is in one of a few states: running, awaiting a person, blocked, completed or cancelled.

* **Blocked, recoverable.** The agent or its host failed before its work could finish, during the first attempt or after you had decided something. **Resume workflow** (`aw continue`) retries
  the same work, in the same native conversation when there is one, with no new decision. The agent is briefed again, because what reached it before the interruption cannot be known: the task
  as given, where it stands, what is in force and how to read every change of it. Only its workflow signals and the controller's checks move the task on: what you or the agent write in its
  terminal while the task is blocked records nothing. How long a task's history has grown never blocks it.
* **Blocked, not recoverable.** The verification stayed unresolved, a stage rule was violated, or nothing durable says what an interrupted agent was doing. Only **Abort** is offered; AgenticWorkflow
  never restarts an agent from a guess.
* **Accepted, not completed.** A finalization your ACCEPT authorized was interrupted. It is only ever [rolled forward](#recovering-an-interrupted-finalization): such a task is never resumed, blocked,
  sent back or aborted.
* **Controller restarted.** The next controller reconciles interrupted work before serving anyone: it completes accepted finalizations, resumes what followed a decision when that is provably resumable, leaves an interrupted
  first attempt blocked for you to resume, never starts a second agent beside an old one, and blocks the rest with a reason.
* **Missing binding.** Bind a profile to the role, then resume the workflow.

See [architecture.md](architecture.md#supervision-and-recovery) for how this is enforced.
