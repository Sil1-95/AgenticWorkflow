# AgenticWorkflow 0.3.0 (Alpha)

Windows x64. Download `AgenticWorkflow-0.3.0-win-x64.zip`, extract it and run `install.ps1`. Alpha software: not for work you cannot check or recover yourself. Finish or abort your tasks before
[updating from 0.2](#incompatible-with-02).

## What it does

* **Requirements and designs are project files.** A WHAT is written and approved as files in the OpenSpec layout; a HOW is a design per capability. An approval is bound to the exact files and stops
  standing when they, or what a design was made against, change.
* **WHAT and HOW are independent and conditional.** Either can be required without the other, by you or on the agent's evidence. A task with neither creates and observes no specification files.
* **Task context is durable.** What was decided and the state of the work are recorded outside the model's conversation. Agents read them back with a read-only tool; you read the same with `aw context`
  or the cockpit.
* **Independent assurance.** Reviewers and provers may run the project's own verification and are held to the verified candidate. A failed proof is repaired or re-checked once by a fresh prover; an
  inconclusive one is told apart from a failure and says what evidence is missing.
* **Proofs cite recorded evidence.** Each command a prover runs and each file it observes gets a reference minted by AgenticWorkflow; a proof cites those, keeps what they resolve to, and
  cannot cite evidence of an earlier candidate.
* **Cockpit supervision.** A task is read through Current, Work and History: what needs you, why the workflow is where it is, what is authoritative and who is working.
* **ACCEPT finalizes the specifications.** The preview says what will be created, replaced and archived. On your ACCEPT of exactly that, the controller (no agent) makes the accepted WHAT and HOW current
  truth and archives the change. A task with an approved WHAT or HOW therefore needs ACCEPT even where it is configured without it.
* **Interrupted finalization rolls forward.** After ACCEPT, an interruption is completed exactly as accepted: the running controller retries it by itself, and it is also completed on controller start
  and before the project is next used. A conflict or damaged recovery
  material stops it, changes nothing further and is shown as needing you.

## Known limitations

* Windows x64 only.
* No migration: this is pre-release software and its state formats change.
* If the kept accepted result or the pending-finalization record is lost or damaged after your ACCEPT, the project stays stopped until you restore it. There is no command to override or abandon an
  accepted finalization.
* Finalization writes one file at a time. It survives a stopped process; it is not a transaction for programs reading the specifications meanwhile.
* Concurrent changes to the same specifications are not reconciled or rebased: the later ACCEPT is refused. `RENAMED` requirements are not supported in a delta.
* Enforcement on agent sessions is not a sandbox, and nothing proves that a caller of a human operation is a person. See `SECURITY.md`.

## Incompatible with 0.2

* Runs recorded by 0.2 are not supported. Finish or abort them before updating.
* WHAT and HOW proposals are files in the project, not text carried by the proposal.
* A task with an approved WHAT or HOW can no longer complete without ACCEPT, and accepting it from the command line requires `--finalization <fingerprint>`.
* The task read model printed by `aw status --json` has `schemaVersion` 5.
* The project configuration format is unchanged (`"version": 2`).

# AgenticWorkflow 0.2.0 (Alpha)

Windows x64. Download `AgenticWorkflow-0.2.0-win-x64.zip`, extract it and run `install.ps1`. Read [Breaking changes](#breaking-changes) before updating from 0.1.0.

## Workflow

* **Four roles.** The **Primary** takes part in every task and does the work by default. A **Worker** is a separate execution agent that starts only when work is delegated to it. A **Reviewer** and a **Prover** are fresh sessions that start when a task requires REVIEW or PROVE; they may run project-native verification but may not modify the implementation they judge.
* **Execution strategy.** Each task is **Adaptive** (default: the Primary works and may delegate), **Primary only** (no delegation) or **Delegate execution** (a Worker does the work). Set a project default with `executionStrategy`, or choose per task (`aw run --execution`, or the cockpit).
* **Explicit role bindings.** Every role runs under a profile you select; nothing is substituted. A role that has not yet started in a task can be given another profile (`aw bind`, or the cockpit). The Primary is bound when the task starts and is not rebound. A task that needs an unbound role stops until you bind it.
* **Proof Contract first.** While a task requires PROVE and has no Proof Contract for its current meaning, the Primary's session is locked: nothing is implemented or delegated until the contract is bound.
* **Explicit no-change outcome.** A task that leaves the project unchanged no longer completes just because the checks pass. The Primary must state that no change is required, with a reason and evidence; the checks and any required REVIEW, PROVE and ACCEPT still apply. Without that statement the task is blocked.
* **ACCEPT, REVIEW and PROVE.** The project setting `acceptance` (`none` by default, or `human`) decides whether verified work waits for your ACCEPT, and can be overridden per task. REVIEW and PROVE are required per task, by you or at the agent's request. A `custom` project may define no checks, only with `acceptance: human`: nothing is then reported as verified.
* **Cockpit.** Set up and edit the project configuration, review command trust, choose roles and strategy for a task, see the project's tasks, and change the profile of a role that has not started.

## Configuration

* The project configuration is `.aw/agenticworkflow.json`, schema `"version": 2`.
* Profiles are exactly the ones the project file defines. No profile is built in.
* Project settings are the defaults for new tasks. A started task keeps the execution settings recorded when it started; editing the file changes new tasks only.
* The configuration can be edited from the cockpit or with `aw project update`.

## Security

* A project's verification checks and the commands it lets agents run take effect only after you trust them on your machine (`aw project trust-commands`, or the cockpit review). Trust is stored outside the repository, for one workspace folder and one exact command policy; changing the policy requires a new review.
* Managed agent sessions are denied `aw`'s human-control operations.
* Every managed session refuses Git commands that change the repository, `dotnet nuget`, `publish` and `pack`, and `curl`, `wget`, `Invoke-WebRequest` and `Invoke-RestMethod`, including common wrapped shell forms. A project cannot allow them again.
* Everything in `.aw/` is a protected path of every task: a task that changes it fails verification.
* Programs AgenticWorkflow launches for itself, such as Git and the agent harness, are not taken from the project folder.
* Redirected and piped output of `aw` is UTF-8.

These are enforcement boundaries on managed sessions, not a sandbox. `SECURITY.md` in the release describes their limits.

## Breaking changes

AgenticWorkflow is pre-release software: state, configuration and protocol formats from before 0.2 are not supported, and nothing is migrated.

* The old project configuration format (version 1) is not read. Create a version 2 configuration.
* A root `agenticworkflow.json` is not read. The file is `.aw/agenticworkflow.json`.
* The `--config` option is removed.
* `aw run --profile` is removed. Use `--primary-profile`.
* The `root` role name is not accepted. The role is `primary`.
* The built-in `claude-code-local` profile is removed. Define the profiles you use.
* Runs, events and role bindings written by 0.1.0 are not supported. Finish or abort running tasks before updating.
* The controller protocol is version 2. A 0.1.0 controller and a 0.2.0 `aw` do not talk to each other.
* The task read model printed by `aw status --json` has `schemaVersion` 2.
* Existing projects must have their commands trusted before a task starts.

## Updating from 0.1.0

1. Finish or abort your 0.1.0 tasks.
2. Run `install.ps1` from the 0.2.0 release. It stops an idle controller, and changes nothing if one is still supervising tasks.
3. Move your project configuration to `.aw/agenticworkflow.json` in the version 2 format.
4. Review and trust the project's commands.
