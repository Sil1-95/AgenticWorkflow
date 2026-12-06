namespace AgenticWorkflow.Cli;

internal static class Help
{
    public static string For(string? command) => command switch
    {
        "run" => Run,
        "status" => Status,
        "show" => Show,
        "spec" => Spec,
        "context" => Context,
        "runs" => Runs,
        "abort" => Abort,
        "accept" => Accept,
        "approve" => Approve,
        "request-changes" => RequestChanges,
        "continue" => Continue,
        "bind" => Bind,
        "answer" => Answer,
        "ctl" => Ctl,
        "project" => Project,
        "harnesses" => Harnesses,
        "attach" => Attach,
        "doctor" => Doctor,
        _ => Overview,
    };

    private const string Overview = """
        aw - run one bounded task through a native coding agent, with controller-owned verification and, when you ask for it, a final human ACCEPT.

        Usage:
          aw run [--workspace <dir>] [--acceptance none|human] [--require what|how|review|prove|what,how,review,prove] [--interactive | --non-interactive] "<task>"
          aw run [--workspace <dir>] [--acceptance none|human] [--require what] [--interactive | --non-interactive] --task-file <file>
          aw runs [--limit <n>]
          aw status <run-id> [--json]
          aw spec show <run-id> [--gate <gate-id>] [--artifact <path> | --all] [--working]
          aw context <run-id> [--history [--after <revision>] | --json]
          aw accept <run-id> [--gate <gate-id>] [--finalization <fingerprint>]
          aw approve <run-id> --gate <gate-id> [--interactive | --non-interactive]
          aw request-changes <run-id> --feedback "<what to change>" [--gate <gate-id>] [--interactive | --non-interactive]
          aw answer <run-id> --question <question-id> --text "<your answer>" [--interactive | --non-interactive]
          aw continue <run-id> [--interactive | --non-interactive]
          aw bind <run-id> --role <primary|worker|reviewer|prover> --profile <profile-id>
          aw abort <run-id>
          aw show [--workspace <dir>]
          aw ctl health | tasks [--limit <n>] | task <task-id> | stop [--force] | send [--request-file <absolute path>]
          aw project inspect [--workspace <dir>]
          aw project init --workspace <dir> --request-file <absolute path>
          aw project trust-commands | untrust-commands [--workspace <dir>]
          aw harnesses
          aw attach <run-id> [--describe]
          aw doctor [--workspace <dir>] [--json]
          aw <run|approve|request-changes|answer|accept|abort|continue|bind> ... [--direct]
          aw --help | --version

        Commands:
          run              Start a run: agent works, the controller verifies, then the run completes (acceptance none, the default) or the ACCEPT gate opens (acceptance human).
          runs             List the most recent runs (id, state, start time, workspace, task) to find a run id again. Reads the durable state only.
          status           Replay a run's durable event stream and show its state and pending gate (works from any later process).
          spec             Read the WHAT or HOW a run proposed: its decisions and files, and their content exactly as offered ('spec show'). Read-only.
          context          Read the durable context of a run's task: the task as given, every later change of it, and what is approved. Read-only.
          accept           ACCEPT the result at the run's gate (acceptance human only); the run completes. A change-based task first has its accepted WHAT and HOW promoted into the current specifications and its change archived (status shows what; --finalization binds to it). No agent or model is involved.
          approve          APPROVE the agent's WHAT proposal (the requirements) or HOW proposal (the design); the agent then continues in its own conversation. Completes nothing.
          request-changes  Do not accept / approve: close the gate, give feedback, and continue the work in the agent's own native conversation (resumed when possible).
          continue         Retry the work a runtime failure blocked (the task's first attempt, or what followed your decision). No new decision, no new revision.
          bind             Bind a role of a run to one of the project's profiles, or replace the binding of a role that never started; recorded with the run. Starts nothing; then 'aw continue'.
          abort            Cancel a BLOCKED run, or stop at the ACCEPT gate without accepting.
          show             Resolve and validate the project configuration without starting an agent.
          project          Typed project operations for integrations (a Herdr mod): 'inspect' describes a workspace as JSON, 'init' creates its configuration from confirmed choices.
          harnesses        What each installed harness offers to choose (availability, models, reasoning levels), as JSON. Read-only.
          attach           Attach to the agent's own Herdr session for a run (where its native permissions, trust and login questions are answered), or --describe whether there is one.
          doctor           Diagnose this installation and machine (read-only): version and files, state folder, controller, Git, Herdr, Claude Code, Pi, the cockpit and, inside a project, its profiles.
          ctl              Talk to the local AgenticWorkflow controller (started automatically): typed requests for integrations such as a Herdr mod.
        --direct         With a controller running, 'run', 'approve', 'request-changes', 'answer', 'accept', 'abort' and 'continue' are handed to it (it records the decision and works in the background;
                         follow with 'aw status'). --direct runs the command in this process instead, to its outcome: the administrative and recovery path. See 'aw ctl --help'.

        Exit codes: 0 completed (verified with no acceptance required, or accepted); 2 usage/configuration; 3 run not found; 4 run state unreadable; 11 startup blocked; 12 verification
        unresolved; 13 stale workflow state; 14 runtime error; 15 blocked, native interaction unavailable (nobody attending); 16 aborted; 17 verified,
        awaiting your ACCEPT (the normal end of a run with acceptance human); 18 accept / request-changes / answer / continue refused; 19 the agent asked a
        question and awaits your ANSWER; 20 the agent proposed the WHAT and awaits your APPROVAL; 21 the WHAT stage was violated (blocked);
        22 the agent proposed the HOW and awaits your APPROVAL; 23 the HOW stage was violated (blocked); 24 an independent REVIEW is required but no reviewer profile is bound (blocked); 25 the reviewer modified the workspace (blocked);
        26 the independent review still requires changes after the last turn; 27 formal PROVE is required but no prover profile is bound (blocked); 28 the prover modified the workspace (blocked);
        29 the proof still fails after the last turn; 30 PROVE is required but no Proof Contract was submitted (blocked); 33 doctor found a failing check; 34 the execution strategy was violated (blocked); 35 execution was delegated and no Worker profile is bound (blocked); 36 execution was delegated and the selected Worker could not be started (blocked); 37 nothing was changed and no
        no-change conclusion was given (blocked); 38 current specifications or the approved WHAT or HOW were changed during a turn, an interrupted one included (blocked); 40 your ACCEPT is recorded and its
        finalization did not finish, so the run is not completed yet (not a refusal; a running controller retries what needs no one); 130 cancelled. After an agent reclassification the WHAT/HOW
        proposal is revised and the run ends with exit 20 / 22 again ('aw status' shows 'reclassified').
        See docs/cli.md for the command reference and docs/concepts.md for the workflow.

        """;

    private const string Run = """
        Usage: aw run [--workspace <dir>] [--acceptance none|human] [--require what] [<execution>] [<profiles>] [--interactive | --non-interactive] "<task>"
               aw run [--workspace <dir>] [--acceptance none|human] [--require what] [<execution>] [<profiles>] [--interactive | --non-interactive] --task-file <file>
        <profiles>: [--primary-profile <id>] [--worker-profile <id>] [--reviewer-profile <id>] [--prover-profile <id>]
        <execution>: [--execution adaptive|primary_only|delegate_execution]

        Runs one bounded task in the configured workspace. The run id is printed first; use it with 'aw status'.
        The configuration is the workspace's .aw/agenticworkflow.json. The settings it resolves to now are recorded with the run and are what the run works from until it
        ends; later changes concern later runs.
        Every task is the Primary's: its session starts first and receives the task. Worker, Reviewer and Prover are capabilities that start only when they have a job.
        --execution says how the work may be composed, else the configuration's "executionStrategy", else adaptive:
          adaptive            (default) The Primary does the work itself and delegates to a Worker only for a concrete reason, which is recorded. A selected Worker profile is
                              not a reason. A delegation with no Worker profile selected blocks the run (exit 35) until 'aw bind', then 'aw continue'; one whose Worker
                              cannot be started blocks it (exit 36) until the profile can be launched, or 'aw bind' replaces a Worker that never started. Nothing is delegated in either case.
          primary_only        The Primary does the work; no Worker. An independent reviewer or prover still starts when the run requires one.
          delegate_execution  The Primary owns the task and decides; a Worker, in a conversation of its own (also with the same profile), does the work. A Primary that changes
                              the workspace or never delegates leaves the run BLOCKED (exit 34).
        While the Worker works the Primary does not. Work returns to the Primary's own conversation when something has to be decided again (a request for changes, new evidence
        that a requirement or strategy is wrong, a handback).
        Each role runs under a profile (a harness, a model and a reasoning level) that was named for it: --primary-profile, --worker-profile,
        --reviewer-profile and --prover-profile name one, and a role you do not name uses the project's default ("roles" in the configuration), if it has one. Every selection
        must name a profile the project defines, for a harness this build has, and is recorded with the run. What the run cannot start without (the Primary; the Worker under
        delegate_execution; a reviewer or prover you required) is also checked now: its program is present and its model and reasoning are accepted. Any other selected
        profile is checked when a session of it is first wanted, so one that cannot run does not hold up the task. Nothing is substituted.
        Nothing is committed or pushed, and permission requests are never approved or denied on your behalf.

        Whether the run needs your final ACCEPT is your explicit choice, recorded with the run: --acceptance, else the configuration's "acceptance", else none.
        It is never inferred from the task.
          none   (default) When the controller's checks pass, the controller completes the run itself (exit 0). No gate, no human action. For objective,
                 bounded work that the checks prove.
          human  When the checks pass, the run does NOT complete: the workflow opens its own ACCEPT gate, becomes AWAITING_HUMAN, the agent session ends, and aw
                 exits with 17. The gate is durable; decide it later, from any process, with 'aw accept' or 'aw request-changes'. For work you want to review.
        Only a run with acceptance human can have changes requested: a run that completed without acceptance cannot be reopened.

        --require what makes the WHAT stage mandatory for this run: before anything is implemented, the agent writes the requirements as files of this run's change
        (openspec/changes/aw-<run id>/proposal.md and specs/<capability>/spec.md) and proposes them with the decisions that are yours; you approve those files with
        'aw approve' (exit 20 when it is waiting; 'aw spec show' reads them). The choice is recorded with the run and cannot be removed later. Without it the agent may
        still report that a person must decide the requirements, but only when the outcome of the task is genuinely open; it is then told where to write them. A simple
        task is never held up, creates no such files and has nothing under openspec/ observed or protected. Before approval nothing but the change's own files may be
        written; if anything else is, the run is BLOCKED (exit 21).

        --require review makes an independent REVIEW mandatory: after the ordinary verification passes, a FRESH reviewer session (a new native conversation that never sees the
        working conversation's transcript) reads the implementation against the approved task and reports PASS or CHANGES_REQUIRED with structured findings. It needs a reviewer
        profile: --reviewer-profile or 'roles.reviewer' in the project configuration (an explicit binding, never another role's profile by default; the same profile is allowed
        when you write it). Without one the run is refused before anything starts (a review an agent asks for mid-run waits for 'aw bind'). PASS lets the run complete (acceptance none) or open the ACCEPT gate (acceptance human); CHANGES_REQUIRED resumes the ORIGINAL working conversation
        with the findings, then re-verifies and starts a NEW fresh reviewer. A review is judgment, not verification and not your ACCEPT. The reviewer may run commands but implements nothing: if the
        workspace changed during its session the run is BLOCKED and nothing is absorbed. REVIEW is independent of WHAT and HOW (--require what,review, how,review, what,how,review). The agent may also
        request a review itself; it can never remove the requirement.

        --require prove makes formal PROVE mandatory: the working agent must submit a structured Proof Contract (1-8 claims, each with an acceptance criterion and evidence
        requirements drawn from a closed vocabulary: verification:<check>, review:current-pass, observation:<description>, file:<path>); after verification passes (and the review passes,
        when required) a FRESH prover session reads the contract and a deterministic packet, never a transcript, and reports a verdict per claim (pass, fail, inconclusive) citing
        typed evidence: what the prover observed is cited by the reference returned with it (command:ev-..., file:ev-...), never by number. The overall verdict is derived. It needs a prover profile:
        --prover-profile or 'roles.prover' in the project configuration (an explicit binding; never another role's profile by default). Without one the run
        is refused before anything starts (a proof an agent asks for mid-run waits for 'aw bind'). A pass lets the run complete or open the ACCEPT gate; a not-passed proof is answered as follows.
        A FAIL resumes the ORIGINAL working conversation with a bounded delta, then re-verifies (and re-reviews) and starts a NEW fresh prover; if the agent leaves the candidate unchanged that is a dispute, which exactly one fresh prover adjudicates (a second FAIL ends the run with the findings). An INCONCLUSIVE proof gives the agent one opportunity to make the claim establishable; if nothing justified can be changed the run is BLOCKED (PROOF INCONCLUSIVE - EVIDENCE REQUIRED, exit 39) and 'aw continue' runs a fresh prover over the same candidate once the evidence or condition is available; if the turn limit came first the block says REPAIR OPPORTUNITY PENDING (also exit 39) and 'aw continue' gives the agent that opportunity. The prover may run commands but implements nothing: if the
        workspace changed during its session the run is BLOCKED and nothing is absorbed. PROVE is independent of WHAT, HOW and REVIEW, requires none of them and implies none. The agent may also
        request PROVE itself by submitting a contract; it can never remove the requirement.

        --require how makes the HOW (design) stage mandatory: the agent writes the design as one file per capability it changes the design of
        (openspec/changes/aw-<run id>/specs/<capability>/design.md; a change-level design.md is not a HOW) and proposes them together with the technical decisions that are yours.
        The current design of each such capability is bound automatically; further current designs it only reads may be declared as dependencies and are never changed. You
        approve those files with 'aw approve' (exit 22 when it is waiting; a HOW stage violation is exit 23; 'aw spec show' reads them). It requires no WHAT. --require
        what,how requires both, WHAT first: the design is only written once the WHAT is approved and it is bound to that approval; not every capability of the WHAT needs a design change. Without --require how the agent may still report that a person must approve the design, but only for a consequential one
        with materially different alternatives; a simple task is never held up.

        Reclassification: if the agent finds concrete new evidence that invalidates a stage you already approved, it can report it. The approval is INVALIDATED (it stays
        in the history), the implementation and verification so far become stale, the workspace is kept as provisional work, and the run ends again at exit 20 (WHAT) or 22
        (HOW) with the revised proposal for you to approve. The agent can only raise rigor: nothing is lowered automatically.

        The agent is Claude Code, in its own Herdr session. When it needs a permission its own settings do not already
        grant, it asks you in ITS prompt, not in aw: aw records the wait, prints "NATIVE INTERACTION REQUIRED" with the PowerShell and
        Git Bash commands that attach to that session ('aw status <run-id>' shows them again while the run is live), and keeps waiting until the
        agent resumes. AGENTICWORKFLOW_NOTIFY=toast also shows a best-effort Windows notification. aw never learns what you chose. Operations the tool policy denies
        outright (git history changes, publishing, network fetches) are refused by the agent itself and never prompt.
        --interactive says a person is attending; --non-interactive says nobody is, so the run records AWAITING_HUMAN, stops the session, becomes BLOCKED and
        ends with exit 15 instead of waiting. With neither, a person is assumed only when input and output are a terminal.
        A run that stops otherwise cannot be resumed yet.

        """;

    private const string Status = """
        Usage: aw status <run-id> [--json]

        Replays the run's durable event stream and prints its workflow state, its acceptance requirement, revisions, verification and, when one is waiting,
        the pending ACCEPT gate with the exact commands that decide it.

        With --json, writes the run's structured read model instead: one JSON document on stdout and nothing else, the same facts as the text report plus the
        active stage, every gate with its binding and currentness, review and proof evidence, role bindings and the run's operational facts. A run that cannot be
        read is reported as a JSON document with an "error" object ({"schemaVersion", "error": {"code", "message"}}) and the same exit code as the text form (3: no
        such run, 4: unreadable state; 2: not a run id). A malformed command line is a usage error on stderr, as for every command.

        """;

    private const string Ctl = """
        Usage: aw ctl health [--no-start]
               aw ctl tasks [--workspace <dir>] [--limit <n>] [--no-start]
               aw ctl task <task-id> [--no-start]
               aw ctl stop [--force]
               aw ctl send                  (one typed request as JSON on standard input)
               aw ctl serve [--idle-timeout <seconds>]

        Sends one typed request to the local AgenticWorkflow controller and prints the reply as JSON. The controller is a per-user background process that you never start
        yourself: if none is running, 'aw ctl' starts one, waits (up to 20 seconds) until it answers, and then makes the request. Many simultaneous commands start exactly one.

          health   The controller's status, identity, version and the protocol versions it speaks.
          tasks    The most recent tasks (default 20, at most 200), newest first, each with its state, stage and workspace. Every project's, or with --workspace only the
                   tasks of that project, however its path is written.
          task     One task's full structured read model: byte-for-byte what 'aw status <task-id> --json' prints.
          stop     Ask the controller to stop (it also stops by itself after 30 minutes with no client and no agent work) and return once it has. Does nothing when none is running. A
                   controller that is working on a run refuses unless --force is given; what a forced stop interrupts is durable and is resumed by the next controller.
          send     Sends the one typed request given as JSON on standard input ({"operation": ...}) and prints the reply. The operations are start_task, answer_clarification, approve,
                   request_changes, accept, abort and continue_task, besides the read-only ones; each names the task and gate it decides and the exact state it was shown (see docs/architecture.md).
                   A malformed or unknown request is refused here, before anything is sent.
          serve    Run the controller in the foreground, for development and debugging. Ctrl+C stops it.

        The controller listens only on a local endpoint private to your operating-system user (a named pipe on Windows, a Unix-domain socket on Linux and macOS); it opens no
        network port. The controller owns the runs it works on: it holds each run's lock while an agent works, so no other process can drive the same run (the lock is released by the
        operating system if the controller dies, and the next controller resumes what can be resumed safely). 'aw status', 'aw runs' and every other read keep working directly. Failures are JSON ({"schemaVersion": 2, "error": {"code": ..., "message": ...}}, as for 'aw status --json') with exit 2 usage, 3 not found, 4 state unreadable, 31 controller unavailable, 32
        incompatible protocol. A client and a controller work together only when they speak the same protocol version (this build: 2); otherwise nothing is done, and the
        controller is stopped with the 'aw' that started it.
        """;

    private const string Runs = """
        Usage: aw runs [--limit <n>]

        Lists the runs kept in the state root, newest first (the 10 most recent unless --limit says otherwise, at most 1000), so a lost run id can be found
        again. Each run shows its id, workflow state (replayed from its durable event stream, as 'aw status' does), when it started, its acceptance
        requirement, its workspace and the first line of its task. Pass an id to 'aw status' for the full picture. A run whose state cannot be read is listed as
        UNREADABLE and left untouched. Starts no agent, makes no model call, writes nothing; works from any later process.

        """;

    private const string Accept = """
        Usage: aw accept <run-id> [--gate <gate-id>]

        ACCEPTS the result at the run's open gate and completes the run. Only runs with acceptance human have a gate; for a run with acceptance none this is
        refused (exit 18), because that run completes by itself and no gate exists. Works from any process, after the run's own process and agent session
        ended; it makes no model call. The decision is the command: nothing else on the line is read as approval.
        It is refused (exit 18, nothing recorded) if there is no open gate, the gate is unknown to the run or already decided, it is stale (the run moved
        past what it describes), the working tree is no longer exactly the state the gate describes, or the files of the approved WHAT or HOW changed or cannot be read. --gate pins the decision to
        the gate you reviewed.

        """;

    private const string Approve = """
        Usage: aw approve <run-id> --gate <gate-id> [--interactive | --non-interactive]

        APPROVES the WHAT (exit 20) or HOW (exit 22) proposal the agent made ('aw status' prints the proposal and its id); the named gate decides which. A HOW approval
        records a human_how_approval semantic revision and resumes the same conversation, pointed at the approved design files; it does not implement or complete anything by itself. The gate id is required: an approval is
        always about a named proposal, so a stale or wrong one cannot be applied by accident, and nothing else on the line is read as approval.
        Records the approval and a new semantic revision (human_what_approval) in one step, returns the run to RUNNING and continues the work in the agent's own
        native conversation, resumed in a new process and pointed at what was approved. Approving implements, verifies and completes nothing by itself: the agent
        implements afterwards and the controller verifies it (the run completes with acceptance none, or its ACCEPT gate opens with acceptance human).
        Refused (exit 18, nothing recorded) when the gate is unknown to the run, already decided, stale, not a WHAT or HOW proposal, or not the run's open gate; when
        the proposal's files no longer say what was offered ('aw spec show') or the preserved copy of them cannot be read; and, for a HOW, when the files of the
        approved WHAT no longer say what was approved or cannot be read.
        If the runtime fails after your approval was recorded, the run is BLOCKED and 'aw continue' retries the same work. To send the proposal back instead use
        'aw request-changes'; to stop, 'aw abort'. The run works from the settings recorded when it started, whatever the project's configuration says now.

        """;

    private const string RequestChanges = """
        Usage: aw request-changes <run-id> --feedback "<what to change>" [--gate <gate-id>] [--interactive | --non-interactive]

        Does NOT accept. At a WHAT proposal it sends the proposal back: the gate is closed (CHANGES_REQUESTED), the feedback becomes a new semantic revision, and the
        same conversation is told to revise the WHAT and not to implement yet; the run ends with exit 20 again once the revised proposal is recorded. A HOW proposal works the
        same way (a human_how_changes revision; exit 22 again once the revised HOW is recorded).
        Closes the open gate as not approved (it can never be accepted afterwards), returns the run to RUNNING under a new semantic
        revision, and continues the work in the agent's own native conversation: it is resumed in a new process and sent your feedback with where the task stands.
        Only when it cannot be resumed (an explicit, reported fallback) is a fresh session started, which is sent the original task as well; earlier changes it
        reads from the task context ('aw context'). The controller then verifies again and a new ACCEPT gate opens (exit 17). Feedback is bounded (2000 characters). The run works from the settings recorded when it started, whatever the project's configuration says now.
        If the runtime fails after your decision was recorded, the run is BLOCKED (exit 14, or 11 / 130) and 'aw continue' retries the same work.

        """;

    private const string Answer = """
        Usage: aw answer <run-id> --question <question-id> --text "<your answer>" [--interactive | --non-interactive]

        Answers a question the agent raised because something the task depends on was missing or ambiguous (the run ended with exit 19; 'aw status' prints the
        question, why it matters and its id). The question id is required: an answer is always about a named question, so a stale or wrong one cannot be applied
        by accident. Free text is valid here because it is an answer; it is never read as an approval, and nothing is accepted by answering.
        Records the answer and a new semantic revision (human_clarification) in one step, returns the run to RUNNING and continues the work in the agent's own
        native conversation, resumed in a new process and sent the question and your answer with where the task stands. Only when it cannot be resumed (an
        explicit, reported fallback) is a fresh session started, which is sent the task as given and your answer. Earlier changes of the task are not
        repeated, however many there are: the agent reads them from the task context ('aw context').
        Then the controller verifies: the run completes (acceptance none, exit 0) or its ACCEPT gate opens (acceptance human, exit 17).
        Refused (exit 18, nothing recorded) when the question is unknown to the run, already answered, stale, or is not the run's open question, or when the files of
        an approved WHAT or HOW no longer say what was approved or cannot be read (restore them, or cancel the run); the answer
        is bounded (2000 characters). If the runtime fails after your answer was recorded, the run is BLOCKED and 'aw continue' retries the same work.
        The run works from the settings recorded when it started, whatever the project's configuration says now. Cancel the run instead with 'aw abort'.

        """;

    private const string Continue = """
        Usage: aw continue <run-id> [--interactive | --non-interactive]

        Retries work a runtime failure interrupted (the run is BLOCKED and 'aw status' says so): the task's own first attempt, or what followed a decision you made with
        'aw request-changes', 'aw answer' or 'aw approve'. Finishing the work by typing into the agent's own pane does not complete anything: only this retry (the Herdr
        cockpit's "Resume workflow") puts the workflow back to work, in the same native conversation when it can be. It is an operational retry, not a decision: it records no new gate decision, no new semantic revision and no new gate, and it takes
        no feedback (the recorded feedback is the requirement). The same native conversation is resumed when it can be (same rules as request-changes); the agent
        is told to inspect the workspace and keep correct work, because the interrupted attempt may already have changed it. The controller verifies whatever
        state results and opens a new ACCEPT gate (exit 17). A failure again leaves the run BLOCKED and retryable.
        Only that one state is recoverable: a run that is RUNNING, AWAITING_HUMAN, COMPLETED or CANCELLED, or BLOCKED for another reason (for example a native
        interaction nobody answered), is refused (exit 18, nothing recorded). The run works from the settings recorded when it started, whatever the project's configuration
        says now; a run whose record cannot be used is not continued (exit 4). If the interrupted turn changed current specifications or the files of an approved WHAT or HOW,
        nothing is started and the run is BLOCKED as a specification violation (exit 38). Cancel instead with 'aw abort'.

        A run whose ACCEPT is recorded but whose specification finalization was interrupted has nothing to retry: continuing it completes that finalization exactly as
        accepted, with no agent and no new decision. When it cannot be completed, the refusal names what stands in the way and nothing is guessed.

        """;

    private const string Bind = """
        Usage: aw bind <run-id> --role <primary|worker|reviewer|prover> --profile <profile-id>

        Binds a role of one run to one of the project's profiles (see 'aw show'), and records the execution configuration the profile resolves to now (its harness, model and reasoning).
        'aw status' lists the roles a run is missing, for example a reviewer after an agent asked for an independent review. A role is never given a profile that was not named here.
        A run keeps what it recorded: editing the configuration changes nothing in it. The profile named here is looked up in the configuration as it is now. This command may replace a role's binding only while the role never started, that is, no agent
        session of it ever started successfully in this run (a failed launch does not count). The Primary starts with the run and is never replaced. A role that started is refused
        (exit 18), also if it has since become unavailable. Binding what a role already has is left as it is.
        It starts nothing: continue the run afterwards with 'aw continue'. It is refused while something is working on the run, and for a profile the harness cannot run or cannot honour (exit 2).

        """;

    private const string Abort = """
        Usage: aw abort <run-id>

        Cancels a BLOCKED run (the usual result of exit 15: its agent session ended; or one whose continuation failed and that 'aw continue' could retry), one left AWAITING_HUMAN by a dead process, or a run waiting at the
        ACCEPT gate (the gate is closed without acceptance). The workflow becomes CANCELLED. It answers nothing the agent asked. A run that is still live
        in another process is answered in the agent's own session there (or stopped with Ctrl+C), not here.

        """;

    private const string Spec = """
        Usage: aw spec show <run-id> [--gate <gate-id>] [--changes | --artifact <path> | --all] [--working]

        A WHAT and a HOW are written as files in the project: openspec/changes/<change>/proposal.md and specs/<capability>/spec.md for the WHAT, specs/<capability>/design.md for the HOW (one per capability it designs),
        beside the current specifications and designs under openspec/specs. The proposal you decide binds those files by their identity, with the decisions the agent
        left to you; a HOW is also bound to what it was designed against: the approved WHAT where the run has one, else the run's intent at that semantic revision. Without options this prints that proposal: its decisions, what changed (against current truth, or since the proposal you last decided), the files it binds,
        its identity and whether the project files still say it. Without --gate it is the proposal awaiting a decision, else the latest one.

          --changes           Print only what changed, so nothing you already know is reread: a design (or the requirements of a capability) against the current one it
                              becomes, a revised proposal against the one you last decided, and a new artifact as an outline. Approving binds the complete artifacts, not this view.
          --artifact <path>   Print one of its files, exactly as it was offered (from the run's preserved copy), and nothing else.
          --all               Print all of its files as offered, each under its path.
          --working           With --artifact or --all: print what the project holds now instead.

        Read-only: nothing is decided or recorded. A preserved copy that is missing or damaged is reported (exit 4) and nothing is shown in its place.

        """;

    private const string Context = """
        Usage: aw context <run-id> [--history [--after <revision>] | --work] [--page [--cursor <cursor>]] [--json]

        The durable context of the run's task, projected from its recorded history and settings: what the task's agents read with their read_task_context tool, and what
        you need when you want to know what was asked, what was decided and where the work stands. Without options it prints where the task stands, what is approved (the
        files, by digest, never their content) and the task exactly as it was given.

          --history           Print every change of the task since it was given, oldest first and complete: requested changes, answers, sent-back proposals, approvals
                              and reported evidence, each with its semantic revision, its source and the recorded words.
          --after <revision>  With --history: only the changes after that semantic revision.
          --work              Print the current work: who holds it and what they may change, the rules and checks, the implementation and its verification, the Proof
                              Contract, the latest review and proof with their findings, and the delegation.
          --page              Print one page of the chosen part, as an agent reads it. A page that is not the last names the cursor to read on with.
          --cursor <cursor>   With --page: the page that cursor names. A cursor of the current work stops being accepted once the work changes.
          --json              Without --page: the whole task context as one JSON document. With --page: that page as one JSON document.

        Read-only, in any state of the run: nothing is decided or recorded.

        """;

    private const string Show = """
        Usage: aw show [--workspace <dir>]

        Validates the project configuration and what a run needs in order to start, and prints what it would use. Starts no agent and makes no model call.

        """;

    private const string Project = """
        Usage: aw project inspect [--workspace <dir>]
               aw project init --workspace <dir> --request-file <absolute path>
               aw project config --workspace <dir>
               aw project update --workspace <dir> --request-file <absolute path>
               aw project trust-commands [--workspace <dir>] [--yes] [--fingerprint <fingerprint>] [--json]
               aw project untrust-commands [--workspace <dir>]

        Reading a project runs nothing it names. The commands it defines (verification checks, and what agents may run without asking) run only once you have trusted
        them on this machine:
        trust-commands    Prints everything that would be trusted and asks you to type 'yes' (without a terminal, nothing is trusted unless --yes is given). --fingerprint
                          trusts only the commands that have that fingerprint (exit 13 otherwise). --json (with --yes and --fingerprint) answers with one JSON document.
                          Changing any of these commands needs a new review; saving the configuration never trusts anything.
        untrust-commands  Withdraws every approval of this project, so that none of its commands runs, in tasks already started either.

        Typed project operations for an integration that must not read or write project files itself. Each of these prints one JSON document.
        inspect  Whether the workspace is configured ('missing', 'invalid' with the problems, or 'ready'), its profiles (harness, model, reasoning, and whether the installed harness can honour each),
                 and, from the files at its root, what could be configured (a suggestion is evidence to confirm, never a default). Read-only.
        init     Creates .aw/agenticworkflow.json in the workspace from the choices in the request file (read once, then deleted): toolchain, profiles, the default profile of the Primary and optionally of the Worker, Reviewer and
                 Prover, the default execution strategy, verification checks, writable and protected paths, acceptance. Nothing is defaulted or invented; the file is validated by the same strict parser 'aw run' uses and
                 an existing configuration is never replaced. The verification checks may be empty only for the 'custom' toolchain with acceptance 'human'.
        config   Prints the configuration as typed values to edit, with the fingerprint of the file. Read-only.
        update   Replaces the configuration with the complete one in the request file ({"expectedFingerprint", "config"}; read once, then deleted), validated as above. The
                 file is replaced in one step, and only while it still has that fingerprint: otherwise nothing is written (exit 13) and it must be loaded again. A
                 change concerns new tasks only: a task already started keeps its own settings and role bindings. While tasks are active, change the configuration with
                 this command or the cockpit, so that it is recognised as your change and not as a task's work. The configuration is the workspace's .aw/agenticworkflow.json.

        """;

    private const string Harnesses = """
        Usage: aw harnesses

        Prints one JSON document describing each supported harness as it is installed here: whether it can be launched (and why not), the models it offers and where they come from, whether a
        model may be typed by hand, and the reasoning levels it accepts. Pi lists its models ('listed': only those can be chosen). Claude Code is started headless, with customizations and tools
        off, to report the models its model picker offers ('offered': not necessarily all an account can use); when it reports none, only the names its own help mentions are offered ('named').
        A typed name is passed to it unverified. Nothing is chosen or defaulted: a profile that sets no model or reasoning keeps the harness's own setting.
        Gives no agent any work, sends no prompt, makes no model call and saves nothing.

        """;

    private const string Doctor = """
        Usage: aw doctor [--workspace <dir>] [--json]

        Diagnoses this installation and machine and prints PASS, WARN or FAIL for each check: the product version and that the installed files are whole, the evidence hook and the Pi extension,
        whether the state folder is writable, the controller (it is started if none is running, as any command would, and reported with its version and number of active runs), Git, Herdr's
        'hc', Claude Code and Pi (each optional, at least one needed), the Herdr cockpit (a copy, with its command-palette entry, pointing at this aw, at this version) and, when run inside a
        project (or with --workspace), whether the project's configuration is valid and its profiles can run here.
        It starts no agent and makes no model call, and prints no secret or conversation reference. Exit 0 when nothing failed (warnings are optional things that are missing); 33 when something did.
        --json prints the same result as one JSON document.

        """;

    private const string Attach = """
        Usage: aw attach <run-id> [--describe]

        Attaches this terminal to the agent's own Herdr session for the run, where the agent's permission, trust and login questions are answered by a person (aw never answers them). With
        --describe it prints one JSON document saying whether such a session exists and what the harness reports it is doing, and attaches nothing. Only a run that a process is working on has one.

        """;
}
