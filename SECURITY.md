# Security

AgenticWorkflow is a **local, single-user** tool. This page states what it protects, what it does not, and how to report a problem.

## Local IPC design

* The controller is reachable through one local endpoint, private to the current operating-system user: a named pipe created with `CurrentUserOnly` and `FirstPipeInstance` on Windows, or a
  Unix-domain socket in a `0700` directory (`0600` socket) with a kernel peer-credential check on both sides on Unix. If a protection layer cannot be established the controller does not
  start; it never falls back to a weaker endpoint.
* **There is no HTTP or TCP listener**, in the controller or in the Herdr cockpit.
* Requests are a closed set of typed operations in bounded, versioned frames. There is no operation that executes a string, shell command, path or script, a request with an unknown member is
  refused, and malformed, oversized or incompatible messages change nothing.
* The Herdr cockpit calls `aw` with an argument list (no shell). Text a person typed travels in a request file that is read once, bounded to 64 KiB and deleted, never on a command line.

## What the workflow enforces

* **A project's commands wait for your trust.** Reading `.aw/agenticworkflow.json` runs nothing. Its verification checks, and what it lets agents run without asking, take effect only once
  you have [trusted that command policy locally](docs/configuration.md#trusting-a-projects-commands). The trust is kept outside the repository, for one workspace folder and one exact policy,
  and can be withdrawn. Managed agent sessions are denied the trust operation and are not given a workflow signal that can grant command trust (see *Human control* below). Trust lifts none
  of the refusals below. It covers commands as written, not what they go on to run.
* **No program from the project by accident.** Programs the product launches for itself, such as Git and the agent harness, are not taken from your project folder, so a `git.exe` or
  `claude.exe` planted there does not stand in for them. AgenticWorkflow also observes a repository without starting a file-system monitor its Git settings name. Other Git settings of a repository you obtained other than by cloning, such as content filters, can still make Git run programs.
  Verification checks are different: they are the project's own commands, and run [as you reviewed and trusted them](docs/configuration.md#verification-checks).
* **No natural-language approval.** A decision is a typed operation naming the gate and the exact revision and content hash it was shown; stale or duplicate decisions are refused.
* **No auto-approval.** AgenticWorkflow never answers, allows or denies an agent's native permission, trust or login prompt.
* **Controller authority.** Completion comes from the controller's own verification of the working tree, not from anything an agent says. Only one agent of a task writes at a time.
* **Scope is checked, not sandboxed.** Writable agents are given the task's writable scope and protected paths. The controller compares the workspace with the baseline it recorded: a change
  outside the writable scope or to a protected path is detected and prevents successful completion. AgenticWorkflow may give the working agent a repair turn while turns remain; otherwise
  the task blocks. Nothing stops the write itself, and the check [covers only what Git reports](docs/concepts.md#verification-and-evidence).
* **Assurance roles.** Reviewers and provers are launched without file-editing tools but may run commands, which AgenticWorkflow neither sandboxes nor predicts. The workspace is compared after
  their session, and any observed modification blocks the task. This detects a change, it does not prevent one, and sees neither files Git ignores nor anything outside the project.
* **Delegating Primary.** The Primary of a task whose execution must be delegated is launched read-only, and any observed workspace modification blocks the task, until the task has a WHAT or a HOW stage; from then on it may write only its [specification files](docs/concepts.md#the-what-as-project-files): its file tools are refused
  anything else, and any other observed change blocks the task.
* **Approved requirements and designs.** An approval of a WHAT, or of a HOW, is bound to exact files; each is approved on its own. While a task with a WHAT or a HOW stage is implemented, current
  specifications and the files of whatever was approved are refused to file tools, a turn that changed them blocks the task, also when it was interrupted and is only compared on resumption, and
  nothing relies on an approval whose files differ. A shell command can still write them; that is detected, not prevented. A task with neither stage protects nothing under `openspec/` beyond
  its scope.
* **Current truth changes only on your ACCEPT.** The controller, never an agent, promotes accepted specifications, and only the exact result whose fingerprint your ACCEPT named. A finalization that
  was interrupted is completed from a kept copy verified by digest; a conflict, or a missing or damaged record, stops it for you ([recovery](docs/concepts.md#recovering-an-interrupted-finalization)).
  The kept copy and the records are local files like the rest of the state, and files are written one at a time: another program can read the specifications half-finalized.
* **Own sessions only.** The controller ends only what it started: its own isolated Herdr core, or, when you watch a task in your Herdr app, terminals carrying its own labels on your core.
  It never starts or stops your core, and never ends or types into any other terminal.
* **Typing to an agent decides nothing.** A shown agent is an ordinary terminal you can type into. That text reaches the agent, never the workflow: it approves nothing, and the controller still
  verifies the working tree itself.
* **Configuration is a person's.** AgenticWorkflow's own files in a project (everything in `.aw\`) are
  [protected paths of every task](docs/configuration.md#agenticworkflows-own-files-are-protected), so a task whose work creates or changes one fails verification. `aw project update` validates a
  complete configuration and replaces the file only if it is still the one that was loaded. A started task works from the [settings recorded with it](docs/configuration.md#defaults-and-started-tasks),
  so a change never widens what it may do.
* **Refused commands.** Every session refuses `aw`, whose operations are a person's, and the [commands no agent session runs](docs/configuration.md#commands-no-agent-session-runs). A
  project cannot allow them again.
* **Human control.** AgenticWorkflow-managed agent sessions are denied the human CLI and control operations (`aw`) and are expected to use the typed workflow signals, none of which
  approves a gate or rebinds a role. The one thing they can read of the workflow's state is the context of their own task (`read_task_context`): its meaning and the part of its current
  work that the session's role works from. It is read-only and names no task or run. This is an enforcement boundary, with the limits of the tool guard below, not cryptographic proof that a caller is human.
* **The tool guard.** AgenticWorkflow's [tool guard](docs/claude-code.md#the-tool-guard) is asked before every shell command of every session, Claude Code or Pi. It recognises those
  commands named directly or handed to another interpreter in the ordinary ways (`cmd /c`, `powershell -Command`, `bash -c`, `Start-Process` and the like). Claude Code sessions are also
  launched with Claude Code's own deny rules for them, and with its `WebFetch` and `WebSearch` tools denied. A refusal comes before any permission prompt, and a session whose guard does not
  run at launch is not used.
* **Git.** Agent sessions may run only a [small set of Git inspection forms](docs/configuration.md#git-in-agent-sessions); every other Git command is refused rather than offered for
  native approval. This is not a Git sandbox: Git configuration and the programs Git itself starts are not modelled.
* **Not a command or network sandbox.** The guard is not a shell interpreter: a command assembled from variables, encoded, or hidden in a script file is not recognised. A program an agent
  is allowed to run can open connections or change the repository itself. Never approve a prompt for a refused command: it is not a workflow decision.
* **Locked work.** While a required Proof Contract is missing, the guard refuses every tool that could change the project, except file writes to the task's own specification files, and the
  controller checks the workspace after the turn whatever the harness did. A configured check, a command you trusted for the project, may still run.
* **Fail closed.** Ambiguity (an unconfirmed agent host, an unusable baseline, execution settings that cannot be trusted) blocks a task instead of guessing; a second agent is never started beside
  an old one.

## Threat boundary

AgenticWorkflow protects against other users and remote machines, a confused or over-eager agent, and stale or forged UI actions. It is **not a boundary against code running as the same
operating-system user**: such code can already read that user's run files, repositories and credentials. The configured agent runs with the privileges of the user who started it. What it may
do is limited by its harness (Claude Code's permission rules; Pi has no permission prompts, see [docs/pi.md](docs/pi.md#limitations)) and by the tool guard, which recognises command lines
on a best-effort basis and does not stop deliberate obfuscation. Run agents only on repositories you trust, and treat a repository's own agent configuration files as code. The record of
the commands you trusted is a local file like the rest of the state: a program running as you can write it.

## Secrets policy

* Profile definitions contain no launch arguments, environment variables or credentials: a profile is a harness, a model, a reasoning level and a description, and the loader rejects any other
  member. Project configuration also contains what a person writes in it: verification commands, allowed command prefixes, scope and operating guidance.
* Of an agent's execution configuration, events and the read model carry harness, model, reasoning and hashes only.
* Native conversation and session identifiers are stored in a task's events and operational files. Those of the sessions that took part appear in the local read model, so in
  `aw status --json` and the controller's replies, and the cockpit may use them to attribute work to a session and to find it. They are opaque local identifiers, not provider credentials
  or authorization secrets. Model transcripts are not copied into the read model.
* A formal proof keeps what it cites: the commands the prover cited with their output (an excerpt when long), and the exact content of the files it cited with `observe_file`. They are in the
  task's events and read model. A prover that cites a file or a command that prints a secret stores that secret.
* The controller's log contains operation names, ids, exit codes, protocol versions and error type names, never an objective, answer, feedback, agent output, conversation reference or path
  content.
* Task text, answers, feedback, project configuration recorded with a task, copies of proposed specification files and workflow results are stored locally and unencrypted
  ([what is stored locally](docs/configuration.md#what-is-stored-locally)). AgenticWorkflow is not a secrets vault, and cannot tell whether what you type is a secret: do not put passwords,
  API keys or other secrets in them.

## Reporting a vulnerability

Do not open a public issue for a vulnerability. Use GitHub's private vulnerability reporting: on the repository's page, choose *Security → Report a vulnerability*. Include the version
(`aw --version`), your platform, and steps to reproduce.
