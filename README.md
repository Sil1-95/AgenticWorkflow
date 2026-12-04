# AgenticWorkflow

**Status: Alpha**

AgenticWorkflow runs coding agents through a **human-gated, adaptive workflow**. You describe a task, and an agent (Claude Code or Pi) works on it in your repository inside a Herdr
session. A controller verifies the result itself and stops where a person should decide. The agent cannot declare its own work finished.

## The problem it solves

A coding agent left alone proposes its own requirements, judges its own tests and says "done". AgenticWorkflow separates those jobs:

* **The agent brings the intelligence**: it asks questions, proposes requirements and a strategy, and changes code in its own native session.
* **The controller holds the authority**: it records your decisions, runs the checks, compares the workspace with the task's scope, and is the only thing that can complete a task.
* **You decide at gates**: answer a question, approve a proposed WHAT or HOW, accept the result. WHAT, HOW, an independent REVIEW and a formal PROVE are stages added only when
  you require them or the agent asks for them, and rigor is only ever added.

**Requirements and designs are files in your project.** An approved WHAT or HOW is written there, per capability, and becomes the project's current specification only when you ACCEPT the result: the
controller promotes it and archives the change, and completes an interrupted finalization rather than leaving it half done.

See [docs/concepts.md](docs/concepts.md).

## How the pieces relate

```text
You → Herdr cockpit → aw ctl → local IPC → AgenticWorkflow controller → Herdr session running Claude Code or Pi
```

* **Herdr** is the terminal workspace. The AgenticWorkflow cockpit is a Herdr app mod: you set up the project there, then start and follow its tasks. A task's agents run in a tab of the
  project's space, where you can watch them and type to them.
* **AgenticWorkflow** is a .NET 10 application: an event-sourced workflow engine, a per-user controller, and the `aw` command line.
* **Native harnesses** (Claude Code, Pi) stay native. Their own prompts (permissions, "trust this folder") are answered by you in their own session; AgenticWorkflow never answers them.

Every task starts with one agent, the **Primary**, which by default does the work itself. A **Worker** (a separate execution agent), a **Reviewer** and a **Prover** start only when the
task has a job for them. Each role runs under a profile you chose (harness, model and reasoning), and nothing is substituted. See
[roles and profiles](docs/concepts.md#roles-profiles-and-bindings).

## Supported

| | |
|---|---|
| Harnesses | **Claude Code** and **Pi** (tested against Pi 1.6.0), mixed freely across roles |
| Platform | **Windows x64** (tested on Windows 11) |
| Toolchains | `dotnet`, `flutter`, and `custom` for any other environment (for example Unity); verification checks are always your own commands, and a `custom` project may start with none (then only your ACCEPT completes a task) |
| Requires | Windows x64, Git, Herdr with `hc` on `PATH`, Claude Code and/or Pi. The release includes everything else: no .NET SDK, no Node.js, no repository clone. |

**Planned next:** after v0.3.0 validation, the next planned product integration is Codex. It is not part of v0.3.0 and is not supported today; no release date is promised.

## Safety and security

* The agent cannot complete a task: only the controller's own verification of the final working tree, and your ACCEPT when it is required, can. It is always required to change current specifications.
* Approvals are bound to the exact proposal you saw and are refused when stale. Typed text is never an approval.
* Changes outside the writable scope or to protected paths (the project's AgenticWorkflow configuration included) are detected by the controller and prevent successful completion.
  AgenticWorkflow may give the working agent a repair turn while turns remain; otherwise the task blocks. This is not a filesystem sandbox.
* A project's commands run only after you have trusted them on your machine.
* Agent sessions refuse `aw`, and run Git only in simple inspection forms: `git commit`, `git push` and other Git commands are refused. This recognition of command lines is best-effort.
* AgenticWorkflow never answers an agent's native permission or trust prompt and never auto-approves.
* No HTTP or TCP listener. The controller is reachable only through a per-user named pipe, by typed operations only.
* Tasks, including the text you and the agent write, are [stored unencrypted on your computer](docs/configuration.md#what-is-stored-locally). This is not a secrets vault.

See [SECURITY.md](SECURITY.md).

## Get started

1. Download `AgenticWorkflow-<version>-win-x64.zip` and extract it.
2. From the extracted folder, run the installer. It installs for your user only (no administrator rights), puts `aw` on your `PATH` and installs the Herdr cockpit:

   ```powershell
   .\install.ps1
   ```

3. Open a **new** terminal and run `aw doctor`.
4. Open Herdr.
5. Press **Ctrl+Shift+P** and run **Open AgenticWorkflow**.

Re-running `install.ps1` from a newer release is the update; `uninstall.ps1` removes it and keeps your run history. The full walkthrough (prerequisites, initializing a project, profiles, your
first task) is in [docs/getting-started.md](docs/getting-started.md). Building from source is in [CONTRIBUTING.md](CONTRIBUTING.md).

## Documentation

| | |
|---|---|
| [Getting started](docs/getting-started.md) | From the downloaded release to a first task |
| [Concepts](docs/concepts.md) | Stages, gates, bindings, verification, recovery |
| [Architecture](docs/architecture.md) | Cockpit, controller, IPC, state, supervision |
| [Configuration](docs/configuration.md) | `.aw\agenticworkflow.json`, profiles, role bindings, what a task records and what is stored locally ([example](examples/agenticworkflow.json)) |
| [Herdr cockpit](docs/herdr.md) | Using the cockpit |
| [Claude Code](docs/claude-code.md) | Claude-specific profiles, resume, permissions |
| [Pi](docs/pi.md) | Pi-specific profiles, behaviour and limitations |
| [Command line](docs/cli.md) | `aw` reference and exit codes |
| [Contributing](CONTRIBUTING.md) · [Security](SECURITY.md) | Build from source, package, test, report |

## License

AgenticWorkflow is licensed under the [Apache License 2.0](LICENSE) (`Apache-2.0`).

**Development note:** AgenticWorkflow was designed and implemented with AI-assisted development, with human review and final technical and product decisions.
