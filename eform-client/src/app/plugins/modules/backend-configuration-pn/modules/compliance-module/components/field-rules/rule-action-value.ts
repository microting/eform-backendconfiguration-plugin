/**
 * The ActionValue of a "create a follow-up" / "send a reminder" rule, mirroring the server's RuleActionValue:
 * "7" (days 1..365), "7;g=12" (a worker tag), "7;u=1" (urgent) or "7;g=12;u=1", in this order only. A rule saved
 * without options stays bare days. The server refuses a group or urgency on a reminder.
 */
export const RULE_MIN_DAYS = 1;
export const RULE_MAX_DAYS = 365;

const MAX_LENGTH = 255;
const MAX_INT = 2147483647;
const PATTERN = /^([0-9]+)(?:;g=([0-9]+))?(;u=1)?$/;

/** The options of a value, shared by the strict and the editing reading. */
export interface ActionValueDraft {
  workerTagId: number | null;
  urgent: boolean;
}

export interface ActionValue extends ActionValueDraft {
  days: number;
}

/** The parts of a value the server accepts, or null when it refuses the value. */
export function parseActionValue(value: string | null | undefined): ActionValue | null {
  if (!value || value.length > MAX_LENGTH) {
    return null;
  }
  const match = PATTERN.exec(value);
  if (!match) {
    return null;
  }
  const days = Number(match[1]);
  if (!(days >= RULE_MIN_DAYS && days <= RULE_MAX_DAYS)) {
    return null;
  }
  let workerTagId: number | null = null;
  if (match[2] !== undefined) {
    workerTagId = Number(match[2]);
    if (!(workerTagId > 0 && workerTagId <= MAX_INT)) {
      return null;
    }
  }
  return {days, workerTagId, urgent: match[3] !== undefined};
}

/** The value to store. Empty days stay empty (the editor then flags them) so the options are not lost. */
export function formatActionValue(parts: ActionValueDraft & {days: number | string | null}): string {
  return `${parts.days ?? ''}${parts.workerTagId != null ? `;g=${parts.workerTagId}` : ''}${parts.urgent ? ';u=1' : ''}`;
}

/** What the inputs show of a value, also of one that is not valid yet: the days part is the raw text before the options. */
export function readActionValueForEditing(value: string | null | undefined): ActionValueDraft & {days: string} {
  const text = value ?? '';
  const group = /;g=([0-9]+)/.exec(text);
  return {
    days: text.split(';')[0],
    workerTagId: group ? Number(group[1]) : null,
    urgent: text.endsWith(';u=1'),
  };
}
