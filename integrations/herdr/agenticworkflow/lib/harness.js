// Choosing a harness, a model and a reasoning level from what `aw harnesses` reports. Pure, and the same for every harness: nothing here knows one by name.
//
// "" means "the harness's own setting" and is always a choice of its own. Nothing is ever replaced behind the person's back: a choice that stops being valid (the harness changed,
// the list changed) stays selected, is marked as invalid, and blocks the form until the person chooses again.

export const HARNESS_DEFAULT = "";
/** The model choice that stands for "I type the model name myself". It is never sent. */
export const CUSTOM_MODEL = "*custom";

export const MAX_MODEL = 100;
const PLAIN_VALUE = /^[A-Za-z0-9][A-Za-z0-9._:/@+[\]-]*$/;

export const loadingCatalog = () => ({ status: "loading", harnesses: [], message: null });

/** The catalog from an `aw harnesses` result `{ok, value|error}`. */
export function catalogFrom(result, explain = (e) => e?.message ?? "") {
  if (!result?.ok) return { status: "error", harnesses: [], message: explain(result?.error) || "The installed harnesses could not be read." };
  const list = result.value?.harnesses;
  if (!Array.isArray(list)) return { status: "error", harnesses: [], message: "aw answered without a list of harnesses." };
  return { status: "ready", harnesses: list, message: null };
}

export const capabilityOf = (catalog, harness) => (catalog?.harnesses ?? []).find((h) => h.harness === harness) ?? null;

export function harnessOptions(catalog) {
  return (catalog?.harnesses ?? []).map((h) => ({ id: h.harness, label: h.name, disabled: !h.available, note: h.available ? null : (h.problems?.[0] ?? "not available here") }));
}

const defaultOption = { id: HARNESS_DEFAULT, label: "Harness default", note: null };

/** Where a model's name came from, by `modelDiscovery`: never present one source as another. */
const MODEL_SOURCE = { listed: "listed by the harness", offered: "offered by the harness", named: "named in the harness's help" };

export function modelOptions(capability) {
  if (!capability?.available) return [];
  const source = MODEL_SOURCE[capability.modelDiscovery] ?? null;
  const options = [defaultOption, ...(capability.models ?? []).map((m) => ({ id: m.id, label: m.id, note: m.name ?? source }))];
  if (capability.customModelAllowed) options.push({ id: CUSTOM_MODEL, label: "Other model…", note: "type an exact name or alias · not verified" });
  return options;
}

/** The levels valid with the chosen model: a listed model's own, otherwise the harness's. */
export function reasoningLevels(capability, model) {
  if (!capability?.available) return [];
  const listed = (capability.models ?? []).find((m) => m.id === model);
  return listed ? (listed.reasoning ?? []) : (capability.reasoning ?? []);
}

export function reasoningOptions(capability, model) {
  if (!capability?.available) return [];
  return [defaultOption, ...reasoningLevels(capability, model).map((level) => ({ id: level, label: level, note: null }))];
}

/** The model that would be written: the listed one, the typed one, or undefined for the harness's own. */
export function chosenModel(selection) {
  if (selection.model === CUSTOM_MODEL) return String(selection.customModel ?? "").trim() || undefined;
  return selection.model || undefined;
}

/**
 * What is wrong with one harness/model/reasoning selection, as {harness?, model?, customModel?, reasoning?}. Empty means it can be written.
 * @param selection {harness, model, customModel, reasoning}
 */
export function selectionErrors(catalog, selection) {
  const errors = {};
  if (catalog?.status !== "ready") {
    errors.harness = catalog?.status === "loading" ? "Still reading the installed harnesses." : "The installed harnesses could not be read. Try again.";
    return errors;
  }
  if (!selection.harness) {
    errors.harness = "Choose a harness.";
    return errors;
  }
  const capability = capabilityOf(catalog, selection.harness);
  if (!capability) {
    errors.harness = `'${selection.harness}' is not a supported harness.`;
    return errors;
  }
  if (!capability.available) {
    errors.harness = `${capability.name} cannot be used here: ${capability.problems?.[0] ?? "not available"}`;
    return errors;
  }

  const model = selection.model ?? HARNESS_DEFAULT;
  if (model === CUSTOM_MODEL) {
    const typed = String(selection.customModel ?? "").trim();
    if (!capability.customModelAllowed) errors.model = `${capability.name} only runs the models it lists. Choose one of them.`;
    else if (!typed) errors.customModel = "Type the model name, or choose another option.";
    else if (typed.length > MAX_MODEL || !PLAIN_VALUE.test(typed)) errors.customModel = `One value of letters, digits and . _ : / @ + [ ] - (at most ${MAX_MODEL}), for example provider/model-name.`;
  } else if (model !== HARNESS_DEFAULT && !(capability.models ?? []).some((m) => m.id === model)) {
    errors.model = `'${model}' is not a model ${capability.name} offers. Choose again.`;
  }

  const reasoning = selection.reasoning ?? HARNESS_DEFAULT;
  if (reasoning !== HARNESS_DEFAULT && !reasoningLevels(capability, model).includes(reasoning)) {
    errors.reasoning = `'${reasoning}' is not a reasoning level of this ${errors.model ? "selection" : "model"}. Choose again.`;
  }
  return errors;
}
