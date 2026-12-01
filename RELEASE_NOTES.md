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
