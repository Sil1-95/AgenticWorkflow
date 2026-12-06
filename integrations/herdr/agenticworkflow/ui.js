// Small gpui-kit element helpers shared by the screens. Presentation only: no workflow logic and no I/O.
//
// Everything pressable is a gpui Button, so it can be reached and pressed from the keyboard.

import { div } from "gpui-kit";
import { v_flex, h_flex, Button, Input, Textarea, TextView } from "gpui-base";
import { theme } from "herdr";
import { literalMarkdown } from "./lib/text.js";

// What is on screen right now that a click or typing can reach, rebuilt on every render. Only the dev driver (driver.js, off unless install.mjs --driver) reads it: it lets a
// live acceptance run invoke exactly the handler a click would, without pointer automation on a real display.
export const registry = { press: new Map(), inputs: new Map() };

export const resetRegistry = () => {
  registry.press.clear();
  registry.inputs.clear();
};

/** A clickable element's handler, recorded under its element id, and returned so the caller still wires it. */
export const press = (id, handler) => {
  registry.press.set(id, handler);
  return handler;
};

const toneColor = (t, tone) => ({ attention: t.blocked, blocked: t.blocked, working: t.working, done: t.done, idle: t.muted, good: t.done, muted: t.dim })[tone] ?? t.muted;

/** A focusable, clickable surface; the caller draws it. A disabled one takes neither pointer nor keyboard. */
export function pressable(id, onPress, { disabled = false } = {}) {
  const t = theme();
  const el = Button.new(id).flex().items_center().border_1();
  if (disabled) return el.disabled(true);
  const handler = press(id, () => onPress?.());
  return el.cursor_pointer().focus((s) => s.border_color(t.accent)).on_click(() => handler());
}

export function button(id, text, { style = "secondary", disabled = false, onClick } = {}) {
  const t = theme();
  const primary = style === "primary";
  const danger = style === "danger";
  const fg = disabled ? t.dim : primary ? t.solid_foreground : danger ? t.blocked : t.foreground;
  const el = pressable(id, onClick, { disabled })
    .h(30)
    .px(12)
    .rounded(7)
    .border_color(primary && !disabled ? t.solid : danger && !disabled ? t.blocked : t.input)
    .bg(primary && !disabled ? t.solid : t.raised)
    .text_color(fg)
    .text_size(12.5)
    .font_medium()
    .child(text);
  return disabled ? el.opacity(0.55) : el.hover((s) => s.opacity(0.88));
}

export function chip(text, tone) {
  const t = theme();
  return div().px(8).h(20).flex().items_center().rounded(10).border_1().border_color(toneColor(t, tone)).text_color(toneColor(t, tone)).text_size(11).child(text);
}

export function heading(text) {
  const t = theme();
  return div().pt(14).pb(4).text_size(11.5).font_semibold().text_color(t.dim).child(text.toUpperCase());
}

export function para(text, { dim = false, size = 12.8 } = {}) {
  const t = theme();
  return div().text_size(size).text_color(dim ? t.dim : t.foreground).whitespace_normal().child(String(text ?? ""));
}

/** Markdown the agent or the model wrote, with links inert (the cockpit never opens anything on a click inside content) and no HTML tag or entity read in it: it is shown as written (`raw_html(false)` shows `<name>` as text; `literalMarkdown` keeps `&lt;` as written). Every text of the cockpit that is markdown is drawn here. */
export function markdown(id, text) {
  return TextView.markdown(id, literalMarkdown(text)).raw_html(false).on_link_click(() => {}).selectable(true);
}

/**
 * Markdown at the cockpit's body size. A bare `markdown()` is drawn at the text view's own, larger default; anything shown beside cards and paragraphs goes through this, so a
 * list the model wrote is as large as the sentence next to it.
 */
export function body(id, text) {
  return div().w_full().text_size(12.8).child(markdown(id, text));
}

/** A part of a card: a heading set below the card's title in prominence, over what the agent or the model wrote, at the card's text size. */
export function cardSection(id, title, text) {
  const t = theme();
  return v_flex()
    .w_full()
    .gap(2)
    .child(div().text_size(12).font_semibold().text_color(t.foreground).child(title))
    .child(body(id, text));
}

export function card(id, { tone, title, children = [] }) {
  const t = theme();
  return v_flex()
    .id(id)
    .w_full()
    .p(12)
    .gap(6)
    .rounded(9)
    .border_1()
    .border_color(tone ? toneColor(t, tone) : t.border)
    .bg(t.surface)
    .when(Boolean(title), (el) => el.child(div().text_size(13).font_semibold().text_color(tone ? toneColor(t, tone) : t.foreground).child(title)))
    .children(children);
}

/** The line under a control: what is wrong with it, or else how to fill it in. */
function underline(el, error, help) {
  const t = theme();
  if (error) return el.child(div().text_size(11.5).text_color(t.blocked).whitespace_normal().child(`⚠ ${error}`));
  if (help) return el.child(div().text_size(11).text_color(t.dim).whitespace_normal().child(help));
  return el;
}

/** A labelled text input with its own message. `key` names it for the dev driver when labels repeat. */
export function field(label, input, { multiline = false, height, error, help, key } = {}) {
  const t = theme();
  registry.inputs.set(key ?? label, input);
  const widget = multiline ? Textarea.new(input) : Input.new(input);
  widget.px(10).rounded(8).border_1().border_color(error ? t.blocked : t.input).bg(t.background).text_size(12.8).text_color(t.foreground);
  if (!multiline) widget.h(34);
  if (height) widget.h(height);
  const el = v_flex().w_full().gap(4).child(div().text_size(11.5).text_color(error ? t.blocked : t.dim).child(label)).child(widget);
  return underline(el, error, help);
}

/** A control that is not a text input (choices, a selector, a list), with the same label and message layout as `field`. */
export function group(label, content, { error, help } = {}) {
  const t = theme();
  const el = v_flex().w_full().gap(4);
  if (label) el.child(div().text_size(11.5).text_color(error ? t.blocked : t.dim).child(label));
  el.child(content);
  return underline(el, error, help);
}

/** One direct child of a form's scroll area, with the fields it holds, so a failed submit can scroll to a field. */
export const row = (element, ...fields) => ({ element, fields });

/** A row of mutually exclusive choices; `selected` is the id chosen, or null when the person has not chosen yet. */
export function choices(idPrefix, options, selected, onPick) {
  const t = theme();
  return v_flex()
    .w_full()
    .gap(4)
    .children(
      options.map((o) => {
        const on = o.id === selected;
        return pressable(`${idPrefix}-${o.id || "none"}`, () => onPick(o.id), { disabled: o.disabled })
          .w_full()
          .px(10)
          .py(7)
          .gap(8)
          .rounded(7)
          .border_color(on ? t.accent : o.disabled ? t.border : t.input)
          .bg(on ? t.selected : t.raised)
          .text_color(o.disabled ? t.dim : t.foreground)
          .text_size(12.5)
          .child(div().w(14).text_color(on ? t.accent : t.dim).child(on ? "●" : "○"))
          .child(div().flex_1().min_w(0).whitespace_normal().child(o.label))
          .when(Boolean(o.note), (el) => el.child(div().text_size(11).text_color(t.dim).child(o.note)));
      }),
    );
}

/** How many options a selector lists before it asks the person to filter. */
export const SELECTOR_PAGE = 40;

/**
 * A drop-down: the current choice, opening into the list of options. A selected value that is no longer offered stays shown, marked invalid, until the person chooses again.
 * @param state {selected, open, filter}  `filter` is an InputState, shown when the list is long
 */
export function selector(id, { label, options, selected, open, filter, error, help, placeholder = "Choose…", onToggle, onPick }) {
  const t = theme();
  const current = options.find((o) => o.id === selected);
  const text = current ? current.label : selected ? `${selected} (not offered)` : placeholder;
  const head = pressable(`${id}-open`, onToggle, { disabled: options.length === 0 })
    .w_full()
    .h(34)
    .px(10)
    .gap(8)
    .rounded(8)
    .border_color(error ? t.blocked : t.input)
    .bg(t.background)
    .text_size(12.8)
    .text_color(current ? t.foreground : t.dim)
    .child(div().flex_1().min_w(0).truncate().child(text))
    .child(div().text_color(t.dim).child(open ? "▴" : "▾"));

  const body = v_flex().w_full().gap(4).child(head);
  if (open) {
    const needle = (filter && options.length > 8 ? filter.value() : "").trim().toLowerCase();
    const matching = needle ? options.filter((o) => String(o.label).toLowerCase().includes(needle)) : options;
    if (filter && options.length > 8) body.child(field("Filter", filter, { key: `${id}-filter` }));
    body.child(choices(id, matching.slice(0, SELECTOR_PAGE), selected, onPick));
    if (matching.length === 0) body.child(para("Nothing matches.", { dim: true, size: 11.5 }));
    if (matching.length > SELECTOR_PAGE) body.child(para(`${matching.length - SELECTOR_PAGE} more: type to filter.`, { dim: true, size: 11.5 }));
  }
  return group(label, body, { error, help });
}

/** An on/off row as wide as the form, read from the left like the choices above it. */
export function toggle(id, label, on, onToggle) {
  const t = theme();
  return pressable(id, () => onToggle(!on))
    .w_full()
    .justify_start()
    .min_h(40)
    .px(10)
    .py(8)
    .gap(10)
    .rounded(7)
    .border_color(on ? t.accent : t.input)
    .bg(on ? t.selected : t.raised)
    .text_size(13.5)
    .text_color(t.foreground)
    .child(div().w(24).text_size(20).text_color(on ? t.accent : t.dim).child(on ? "☑" : "☐"))
    .child(div().flex_1().min_w(0).whitespace_normal().child(label));
}

export function notice(text, tone = "attention") {
  const t = theme();
  return h_flex().w_full().px(12).py(8).rounded(8).border_1().border_color(toneColor(t, tone)).text_color(toneColor(t, tone)).text_size(12.5).child(div().flex_1().min_w(0).whitespace_normal().child(String(text ?? "")));
}

export { toneColor };
