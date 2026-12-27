/**
 * The ActionValue of a "create a follow-up" / "send a reminder" rule, mirroring the server's RuleActionValue:
 * "7" (days 1..365), then the options in this order only: ";g=12" (a worker tag), ";u=1" (urgent), ";c=1" (the
 * round's photos and comment go with the follow-up) and ";t=<text>" (the follow-up's own task text, the rest of the
 * value). A rule saved without options stays bare days. The server refuses any option on a reminder.
 */
export const RULE_MIN_DAYS = 1;
export const RULE_MAX_DAYS = 365;

const MAX_LENGTH = 255;
const MAX_INT = 2147483647;
const PATTERN = /^([0-9]+)(?:;g=([0-9]+))?(;u=1)?(;c=1)?(?:;t=([\s\S]*))?$/;
const TEXT_MARK = ';t=';
/** The longest own task text (RuleActionValue.MaxTextLength). */
export const RULE_MAX_TEXT_LENGTH = 200;
// eslint-disable-next-line no-control-regex
const CONTROL_CHARACTER = /[\u0000-\u001f\u007f-\u009f]/;

/** The options of a value, shared by the strict and the editing reading. */
export interface ActionValueDraft {
  workerTagId: number | null;
  urgent: boolean;
  /** ";c=1": the follow-up carries the round's photos and comment. Absent is off. */
  carriesEvidence?: boolean;
  /** ";t=": the follow-up's own task text. Absent or empty is the default title. */
  text?: string;
}

/** An own task text the server accepts: 1 to 200 characters once trimmed, on one line. */
export function isValidRuleText(text: string): boolean {
  const trimmed = text.trim();
  return trimmed.length > 0 && trimmed.length <= RULE_MAX_TEXT_LENGTH && !CONTROL_CHARACTER.test(trimmed);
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
  const text = match[5];
  if (text !== undefined && !isValidRuleText(text)) {
    return null;
  }
  const parsed: ActionValue = {days, workerTagId, urgent: match[3] !== undefined};
  if (match[4] !== undefined) {
    parsed.carriesEvidence = true;
  }
  if (text !== undefined) {
    parsed.text = text;
  }
  return parsed;
}

/** The value to store. Empty days stay empty (the editor then flags them) so the options are not lost. */
export function formatActionValue(parts: ActionValueDraft & {days: number | string | null}): string {
  return `${parts.days ?? ''}${parts.workerTagId != null ? `;g=${parts.workerTagId}` : ''}${parts.urgent ? ';u=1' : ''}`
    + `${parts.carriesEvidence ? ';c=1' : ''}${parts.text ? TEXT_MARK + parts.text : ''}`;
}

/** What the inputs show of a value, also of one that is not valid yet: the days part is the raw text before the options. */
export function readActionValueForEditing(value: string | null | undefined): Required<ActionValueDraft> & {days: string} {
  const raw = value ?? '';
  // The text is the rest of the value, so a ";u=1" typed into it is not an option.
  const mark = raw.indexOf(TEXT_MARK);
  const head = mark < 0 ? raw : raw.slice(0, mark);
  const options = head.split(';');
  const group = /;g=([0-9]+)/.exec(head);
  return {
    days: options[0],
    workerTagId: group ? Number(group[1]) : null,
    urgent: options.includes('u=1'),
    carriesEvidence: options.includes('c=1'),
    text: mark < 0 ? '' : raw.slice(mark + TEXT_MARK.length),
  };
}
