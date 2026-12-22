// Every word the windows show, in one catalog (design §10, rule U7). English in v0.1; Vetoable.setMessages(locale, dict)
// adds a language, and the nearest lang attribute picks it. Texts the server writes for people come as {code, params,
// text}: a window shows the catalog's "server.<code>" when it has one, else the server's text. No version-control words
// here (a test reads this file): a change is proposed, waits, is approved, applied, goes stale, rejected, withdrawn, taken
// back.
import type { ServerText } from '@vetoable/client';
import { enChanges } from './catalog/en-changes.js';
import { enRecords } from './catalog/en-records.js';
import { enAudit } from './catalog/en-audit.js';
import { enRuns } from './catalog/en-runs.js';
import { enAgents } from './catalog/en-agents.js';
import { enChat } from './catalog/en-chat.js';
import { enConsole } from './catalog/en-console.js';
import { enQuestions } from './catalog/en-questions.js';
import { enReview } from './catalog/en-review.js';
import { enSettings } from './catalog/en-settings.js';

export const en = { ...enChanges, ...enRecords, ...enAudit, ...enRuns, ...enAgents, ...enChat, ...enConsole, ...enQuestions, ...enReview, ...enSettings } as const;

export type MessageKey = keyof typeof en;
export type Messages = Partial<Record<MessageKey | `server.${string}`, string>>;

const catalogs = new Map<string, Messages>([['en', en]]);

/** Adds or extends a language: Vetoable.setMessages('de', {...}). Missing keys fall back to English. */
export function setMessages(locale: string, dict: Messages): void {
  const key = locale.toLowerCase();
  catalogs.set(key, { ...(catalogs.get(key) ?? {}), ...dict });
}

function lookup(locale: string, key: string): string | undefined {
  const l = locale.toLowerCase();
  const tries = [l, l.split('-')[0]!, 'en'];
  for (const t of tries) {
    const v = (catalogs.get(t) as Record<string, string> | undefined)?.[key];
    if (v !== undefined) return v;
  }
  return undefined;
}

export type Params = Readonly<Record<string, string | number>>;

function fill(s: string, params: Params): string {
  return s.replace(/\{(\w+)\}/g, (m, k: string) => (k in params ? String(params[k]) : m));
}

/** The catalog's text for this key in this language, with {params} filled. */
export function msg(locale: string, key: MessageKey, params: Params = {}): string {
  return fill(lookup(locale, key) ?? key, params);
}

/** A server text: the catalog's "server.<code>" if there is one, else the server's own words. */
export function serverText(locale: string, t: ServerText): string {
  const own = t.code ? lookup(locale, `server.${t.code}`) : undefined;
  return own !== undefined ? fill(own, t.params ?? {}) : t.text;
}
