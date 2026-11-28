// A project's commands on screen: the short status shown where a project is set up or used, and the review, which is the only place the cockpit asks for trust. Presentation
// only; the wording is in lib/trust.js and the view hands the person's decision to `aw`. Command text comes from the project and is only ever shown as plain text.

import { div } from "gpui-kit";
import { v_flex, h_flex } from "gpui-base";
import { displayPath } from "../lib/text.js";
import { needsTrust, REVIEW_BUTTON, reviewSections, trustStatus } from "../lib/trust.js";
import { button, card, notice, para, row } from "../ui.js";

/**
 * The status of a project's commands, with the way to review them while they are not trusted; null where there is nothing to trust.
 * @param from where the review returns to: "new" or "project"
 */
export function trustCard(view, commands, workspace, from) {
  const status = trustStatus(commands);
  if (!status) return null;
  const children = status.summary.map((line) => para(line, { size: 11.5 }));
  if (status.problem) children.push(para(status.problem, { dim: true, size: 11.5 }));
  if (status.text) children.push(para(status.text, { dim: true, size: 11.5 }));
  if (status.review) children.push(h_flex().child(button("trust-review", REVIEW_BUTTON, { style: "primary", onClick: () => view.openTrust(view.cx, workspace, from) })));
  return card("commands", { tone: status.tone, title: status.title, children });
}

export function trustRows(view) {
  const review = view.trust;
  const rows = [row(div().text_size(16).font_semibold().child("Review project commands")), row(para(displayPath(review.workspace), { dim: true }))];
  const commands = review.commands;
  if (!commands) return [...rows, row(para("Reading the project's commands…", { dim: true }))];

  rows.push(row(para("These come from the project's own configuration. Trusted, they run on this machine with your rights, so trust them only if you know what they do. This is about this machine and this folder, not a decision about a task.")));
  for (const section of reviewSections(commands)) rows.push(row(card(`trust-${section.id}`, { title: section.title, children: section.lines.map((line) => para(line)) })));
  rows.push(row(para("What AgenticWorkflow always refuses stays refused. Changing any of these commands needs your review again.", { dim: true, size: 11.5 })));

  const footer = v_flex().w_full().gap(8);
  if (commands.problem) footer.child(notice(commands.problem, "blocked"));
  const buttons = h_flex().gap(8);
  if (needsTrust(commands)) buttons.child(button("trust-confirm", view.pending.active ? "Trusting…" : "Trust these commands", { style: "primary", disabled: view.pending.active, onClick: () => view.confirmTrust(view.cx) }));
  else footer.child(para("These commands are trusted on this machine.", { dim: true }));
  footer.child(buttons.child(button("trust-cancel", needsTrust(commands) ? "Not now" : "Back", { onClick: () => view.leaveTrust(view.cx) })));
  rows.push(row(footer));
  return rows;
}
