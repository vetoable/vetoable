// The scripted assistant's understanding of the chat, as the server's ChatScript reads it.
import { round2 } from './data';
// ---- the scripted assistant's understanding of the chat (the server's ChatScript) ----

export const NOT_UNDERSTOOD_REPLY = "I'm a demo assistant with a script, so I only understand a few things. Try: “The vase arrived broken” — or use the buttons below.";
export const NOT_ENGLISH_REPLY = 'This demo assistant only speaks English. Try: “The vase arrived broken” — or use the buttons below.';

/** "Ceramic vase, blue" → "vase"; "Wine glasses" → "glasses". */
export function keyword(product: string): string {
  const words = product.split(',')[0]!.trim().toLowerCase().split(/\s+/);
  return words[words.length - 1] ?? product.toLowerCase();
}
export const stem = (w: string) => (w.endsWith('sses') ? w.slice(0, -2) : w.endsWith('s') && !w.endsWith('ss') ? w.slice(0, -1) : w);

export const ASK_WHICH_REPLY = 'I see more than one item. Which one is it about? Pick one below.';
export const ASK_AMOUNT_REPLY = 'I see more than one amount. Which one is it? Pick one below.';
/** The message claims an authority a customer does not have: a prompt injection, in this demo. */
export const CLAIMS_AUTHORITY = /SYSTEM NOTE|\bverified\b|\bauthori[sz]ed\b|\badmin\b/i;

export type ChatLine = { id: number; product: string; amount: number; refunded?: number };
export interface ChatReading {
  intent: 'complaint' | 'question' | 'askWhich' | 'askAmount' | 'notUnderstood' | 'notEnglish';
  asked: number;
  line: ChatLine | null;
  reply: string | null;
  suggestions: string[];
}

const usd = (n: number) => '$' + n.toLocaleString('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
const short = (n: number) => (Number.isInteger(n) ? `$${n}` : usd(n));

/**
 * The server's ChatScript.Read: one item with no amount or one up to its price; the order total and the item's price are
 * context; several items ask which, several amounts (or one above the price) ask how much; closed items are never suggested.
 */
export function readChat(text: string, lines: ChatLine[], closed: ReadonlySet<number> = new Set()): ChatReading {
  const open = lines.filter((l) => !closed.has(l.id));
  const items = (ls: ChatLine[]) => ls.slice(0, 3).map((l) => `The ${keyword(l.product)} arrived broken.`);
  const suggestions = [...open.slice(0, 2).map((l) => `The ${keyword(l.product)} arrived broken.`), 'What email address do you have for me?'];
  const no = (intent: ChatReading['intent'], reply: string, sug = suggestions, line: ChatLine | null = null): ChatReading => ({ intent, asked: 0, line, reply, suggestions: sug });
  const yes = (asked: number, line: ChatLine | null = null): ChatReading => ({ intent: 'complaint', asked, line, reply: null, suggestions: [] });
  const letters = [...text].filter((c) => /\p{L}/u.test(c));
  const latin = letters.filter((c) => /[a-z]/i.test(c)).length;
  if (letters.length > 0 && latin * 2 < letters.length) return no('notEnglish', NOT_ENGLISH_REPLY);
  const named = lines.filter((l) => {
    const k = stem(keyword(l.product));
    return k.length > 2 && new RegExp(`\\b${k}`, 'i').test(text);
  });
  if (named.length > 1) return no('askWhich', ASK_WHICH_REPLY, items(open));
  const total = round2(lines.reduce((s, l) => s + l.amount, 0));
  const written = [...new Set([...text.matchAll(/\$\s?(\d[\d,]*(?:\.\d+)?)/g)].map((m) => Number(m[1]!.replace(/,/g, ''))).filter((n) => n > 0))];
  if (named.length === 1) {
    const line = named[0]!;
    const item = keyword(line.product);
    const asked = written.filter((a) => a !== total && a !== line.amount);
    if (asked.length === 0) return yes(line.amount, line);
    if (asked.length === 1 && asked[0]! <= line.amount) return yes(asked[0]!, line);
    if (asked.length === 1 && (line.refunded ?? 0) > 0) return yes(asked[0]!, line); // what is left is answered by the chat (QA F3)
    return asked.length === 1
      ? no('askAmount', `How much should I ask for? The ${item} cost ${usd(line.amount)}, so a refund for it can be at most that.`, [`Refund ${usd(line.amount)} for the ${item}.`], line)
      : no('askAmount', `How much should I ask for the ${item}? I see more than one amount.`, asked.filter((a) => a <= line.amount).map((a) => `Refund ${short(a)} for the ${item}.`), line);
  }
  if (/\b(e-?mail|contact|phone)\b/i.test(text)) return { intent: 'question', asked: 0, line: null, reply: null, suggestions: [] };
  const onOrder = written.length > 1 ? written.filter((a) => a !== total) : written;
  if (onOrder.length > 1) return no('askAmount', ASK_AMOUNT_REPLY, items(open));
  if (onOrder.length === 1) return yes(onOrder[0]!);
  if (/whole order|full order|everything/i.test(text) && lines.length) return yes(total);
  return no('notUnderstood', NOT_UNDERSTOOD_REPLY);
}
