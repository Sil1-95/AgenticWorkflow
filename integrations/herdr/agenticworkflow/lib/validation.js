// When a form's errors are shown. Pure.
//
// A form has one validator that returns every problem as [{field, message}] in the order the fields appear. It is run on every render, so a message changes or disappears the moment
// the value is corrected. What this class decides is only which of those messages are visible: a field's after the person has left it, all of them once they have tried to submit.

export class FormState {
  constructor() {
    this.touched = new Set();
    this.submitted = false;
    /** What `aw` refused, by field, until that field is edited. */
    this.refused = new Map();
  }

  /** The person left the field, or picked a choice in it. */
  touch(field) {
    this.touched.add(field);
  }

  /** The field's value changed: whatever `aw` said about the old value no longer applies. */
  edited(field) {
    this.refused.delete(field);
  }

  refuse(errors) {
    this.refused = new Map();
    for (const e of errors) if (!this.refused.has(e.field)) this.refused.set(e.field, e.message);
  }

  /** The message to show beside a field, or null. */
  errorFor(field, errors) {
    if (this.submitted || this.touched.has(field)) {
      const found = errors.find((e) => e.field === field);
      if (found) return found.message;
    }
    return this.refused.get(field) ?? null;
  }

  /** A submit attempt: every message becomes visible, and `first` is the field to take the person to. */
  submit(errors) {
    this.submitted = true;
    return errors.length ? { ok: false, first: errors[0].field, count: new Set(errors.map((e) => e.field)).size } : { ok: true };
  }
}

/** The short line shown beside the submit button. The field messages carry the detail. */
export function failureSummary(verb, errors) {
  const count = new Set(errors.map((e) => e.field)).size;
  return `${verb}: ${count} field${count === 1 ? " needs" : "s need"} attention. ${errors[0]?.message ?? ""}`.trim();
}
