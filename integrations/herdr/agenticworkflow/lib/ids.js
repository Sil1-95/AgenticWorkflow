// The restricted identifiers a configuration uses (profiles, verification checks), and how a name a person types becomes one. Pure.
//
// The conversion is always shown beside the field before anything is created, and a name that already is an identifier is kept exactly as typed.

export const MAX_ID = 64;
export const ID_RULE = "lowercase letters, digits and . _ : - (starting with a letter or digit)";

const ID = /^[a-z0-9][a-z0-9_.:-]*$/;

export const isId = (text) => typeof text === "string" && text.length <= MAX_ID && ID.test(text);

/** The identifier a typed name is saved as: accents dropped, lower-cased, every run of other characters a single '-'. Null when nothing usable remains. */
export function idFromName(name) {
  const text = String(name ?? "").trim();
  if (isId(text)) return text;
  const plain = text.normalize ? text.normalize("NFKD").replace(/[̀-ͯ]/g, "") : text;
  const id = plain
    .toLowerCase()
    .replace(/[^a-z0-9_.:-]+/g, "-")
    .replace(/-{2,}/g, "-")
    .replace(/^[^a-z0-9]+/, "")
    .slice(0, MAX_ID)
    .replace(/-+$/, "");
  return id || null;
}
