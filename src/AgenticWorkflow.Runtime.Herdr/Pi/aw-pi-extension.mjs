// AgenticWorkflow's Pi extension. Loaded for ONE Pi session with `-e` (never installed, never discovered, nothing global or project-level is read or written).
// Its entire job:
//   1. host the workflow's MCP server (the same executable and tools that serve Claude Code) for this session only;
//   2. when the session calls one of those tools, hand the call to the AgenticWorkflow hook executable together with the session id of Pi's OWN session manager
//      (never an id the model supplied), so the record is attributed to this session, and stop the turn when the hook says to;
//   3. report, once, the session id / model / thinking level Pi actually started with, so the controller can refuse a launch that was silently clamped or substituted;
//   4. ask the hook before every shell command (so that none runs the workflow's own command line or a prohibited command) and, while the controller has the session
//      locked against changes, before every tool, and block whatever it refuses or cannot be asked about. The launch report says whether the hook answered at all.
//      What is refused is decided by the hook alone, the same for every harness. The extension never allows anything Pi would not, and it never answers a Pi prompt
//      or approves a permission;
//   5. when the controller asks for it (an independent reviewer or prover), hand the hook every shell command that ran: each as it ends, and all of a turn's again as
//      one batch when the turn ends, as Claude Code's hooks do. A command that was blocked or never started is not one. When the hook answers a command with context for
//      the model (an independent prover's evidence reference), exactly that text is appended to the command's own result.
// It has no network access of its own, writes only the one launch report beside it (outside the workspace) and runs only the hook executable named in pi-bridge.json.
import { spawn } from "node:child_process";
import { existsSync, readFileSync, writeFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const here = dirname(fileURLToPath(import.meta.url));
const bridge = JSON.parse(readFileSync(join(here, "pi-bridge.json"), "utf8"));
const TOOL_PREFIX = "mcp__aw__";
const SHELL_TOOLS = new Set(["bash", "powershell"]);
const HOOK_TIMEOUT_MS = 30000;
const recorded = new Set();
const ran = []; // the observed shell commands of the turn under way

// Runs the hook exactly as Claude Code's hook is run: one JSON payload on stdin, the channel directory as the first argument, no shell. Resolves with its stdout and
// its exit code, null when it could not be run to its end.
function runHook(payload, args = []) {
  return new Promise((resolve) => {
    let output = "";
    let child;
    try {
      child = spawn(bridge.hook, [bridge.channel, ...args], { stdio: ["pipe", "pipe", "ignore"], windowsHide: true });
    } catch {
      resolve({ output: "", code: null });
      return;
    }
    const timer = setTimeout(() => child.kill(), HOOK_TIMEOUT_MS);
    child.stdout.setEncoding("utf8"); // a character split between two chunks stays one character
    child.stdout.on("data", (chunk) => (output += chunk));
    child.on("close", (code) => {
      clearTimeout(timer);
      resolve({ output, code });
    });
    child.on("error", () => {
      clearTimeout(timer);
      resolve({ output: "", code: null });
    });
    child.stdin.on("error", () => {});
    child.stdin.end(JSON.stringify(payload));
  });
}

const UNCHECKED = "AgenticWorkflow: this tool could not be checked, so it was refused.";

// What the guard says about this tool call: whether it answered, and why the call may not run (null when it lets it through). Only a clean, silent answer lets it through.
async function askGuard(event, ctx) {
  const { output, code } = await runHook(
    {
      session_id: ctx.sessionManager.getSessionId(),
      hook_event_name: "PreToolUse",
      tool_name: event.toolName,
      tool_input: event.input,
      tool_use_id: event.toolCallId,
      cwd: ctx.cwd,
    },
    bridge.guard.arguments,
  );
  const unanswered = { answered: false, refusal: UNCHECKED };
  if (code !== 0) return unanswered;
  if (output.trim() === "") return { answered: true, refusal: null };
  try {
    const reason = JSON.parse(output).hookSpecificOutput.permissionDecisionReason;
    return reason ? { answered: true, refusal: reason } : unanswered;
  } catch {
    return unanswered;
  }
}

const textOf = (content) => (content ?? []).filter((part) => part.type === "text").map((part) => part.text).join("\n");

// What the hook asks to be told to the model about a call it recorded, or null.
function contextOf(output) {
  try {
    const context = JSON.parse(output).hookSpecificOutput.additionalContext;
    return typeof context === "string" && context !== "" ? context : null;
  } catch {
    return null;
  }
}

// One shell command that ran, as the hook records it: its outcome and output now, and its place in the turn's batch later. The result the model sees is the command's
// own, followed by whatever the hook said about the record.
async function observeCommand(event, ctx) {
  const call = { tool_name: event.toolName, tool_input: event.input, tool_use_id: event.toolCallId };
  ran.push(call);
  const { output } = await runHook({
    session_id: ctx.sessionManager.getSessionId(),
    hook_event_name: event.isError ? "PostToolUseFailure" : "PostToolUse",
    ...call,
    tool_response: { content: textOf(event.content) },
    cwd: ctx.cwd,
  });
  const context = contextOf(output);
  return context ? { content: [...(event.content ?? []), { type: "text", text: context }] } : undefined;
}

// The guard is asked, as for a real call, about a command it always refuses: nothing is run.
async function guardAnswers(ctx) {
  const probe = { toolName: "bash", input: { command: "aw --version" }, toolCallId: "aw-guard-probe" };
  const { answered, refusal } = await askGuard(probe, ctx);
  return answered && refusal !== null;
}

function stopsTurn(output) {
  try {
    return JSON.parse(output).continue === false;
  } catch {
    return false;
  }
}


export default function (pi) {
  if (bridge.mcp) {
    pi.registerMcpServer("aw", { command: bridge.hook, args: ["--mcp", bridge.channel], exposure: "direct" });
  }

  pi.on("session_start", async (_event, ctx) => {
    const report = {
      sessionId: ctx.sessionManager.getSessionId(),
      model: ctx.model ? `${ctx.model.provider}/${ctx.model.id}` : null,
      thinking: pi.getThinkingLevel(),
      guard: await guardAnswers(ctx),
    };
    writeFileSync(join(here, "pi-launch.json"), JSON.stringify(report));
  });

  pi.on("tool_call", async (event, ctx) => {
    const locked = bridge.guard.lockFile !== null && existsSync(bridge.guard.lockFile);
    if (!locked && !SHELL_TOOLS.has(event.toolName)) return undefined;
    const { refusal } = await askGuard(event, ctx);
    return refusal ? { block: true, reason: refusal } : undefined;
  });

  pi.on("tool_result", async (event, ctx) => {
    const command = bridge.observe && SHELL_TOOLS.has(event.toolName);
    if (!command && (!event.toolName.startsWith(TOOL_PREFIX) || event.isError)) return;
    // One observation per tool call, whatever Pi does: the hook is never asked to record the same call twice.
    if (recorded.has(event.toolCallId)) return;
    recorded.add(event.toolCallId);

    if (command) return observeCommand(event, ctx);

    const { output } = await runHook({
      session_id: ctx.sessionManager.getSessionId(),
      hook_event_name: "PostToolUse",
      tool_name: event.toolName,
      tool_input: event.input,
      tool_use_id: event.toolCallId,
      cwd: ctx.cwd,
    });

    if (stopsTurn(output)) ctx.abort();
  });

  // Pi ends a turn once every call of the assistant message has ended, an aborted turn included. The batch lists the commands in the order the model issued them,
  // whatever order they finished in. A command recorded without its batch makes the whole record untrustworthy, so nothing is lost silently.
  pi.on("turn_end", async (event, ctx) => {
    if (ran.length === 0) return;
    const issued = (event.message?.content ?? []).filter((part) => part.type === "toolCall").map((part) => part.id);
    const calls = ran.splice(0).sort((a, b) => issued.indexOf(a.tool_use_id) - issued.indexOf(b.tool_use_id));
    await runHook({ session_id: ctx.sessionManager.getSessionId(), hook_event_name: "PostToolBatch", tool_calls: calls, cwd: ctx.cwd });
  });
}
