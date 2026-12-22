// The client's own shapes - what the windows read after normalize - beside the wire types generated from
// openapi/vetoable.json (./generated/openapi.ts): server texts, /meta as the windows use it, the stream's events. The
// shapes of the records, audit, runs, agents and chat windows are in ./shapes-windows.ts.

// ---- shared ---------------------------------------------------------------------------------------------------------

/** A text written for people by the server: translate by code, else show text (design §10). */
export interface ServerText {
  code: string;
  params?: Readonly<Record<string, string | number>>;
  text: string;
}

/** A console section from a package: a same-origin module that defines a custom element, and the name of that element. */
export interface MetaExtension {
  id: string;
  title: string;
  /** "main" (beside Inbox) or "admin" (under the line). */
  group: 'main' | 'admin';
  script: string;
  element: string;
  right: string | null;
  /** The source id of added instructions this extension shows on a card, and the element (from the same module) that shows them. */
  cardSource: string | null;
  cardElement: string | null;
}

/** GET /meta: who I am and what this server offers me. The server checks every request again. */
export interface Meta {
  apiVersion: string;
  /** What is mapped here: changes, records, audit, agentRuns, agents, chat, events. */
  features: { events?: boolean; [feature: string]: boolean | undefined };
  /** staff: may use the staff endpoints (false when the host's vetoable:staff policy says no; then they answer 403). */
  me: { id: string; name: string; kind: 'person' | 'customer' | (string & { readonly __kind?: never }); staff: boolean } | null;
  /** Rights beyond the changes, so a page shows its windows: read the audit log, see every agent run, administer, see how the assistant is doing, view the settings. */
  can: { readAudit: boolean; viewAgentRuns: boolean; administer: boolean; viewReviewRecord: boolean; viewSettings: boolean; rights: Record<string, boolean> };
  /** The version of the contracts packages build on; 0 when the server does not say. */
  seam: number;
  /** The additive level of the contracts (ADR 0026); 0 when the server does not say. */
  seamLevel: number;
  /** The packages installed on the server (ADR 0026): so a page shows or hides what they bring. */
  packages: { id: string; name: string; version: string; features: string[]; rights: string[] }[];
  /** Sections a package adds to the console (ADR 0026 point 10), only those this person has the right to; the server already left the others out. */
  extensions: MetaExtension[];
}

/** What a field's values are, so a window can show them as people expect (review E4-3). */
export type FieldType = 'money' | 'number' | 'date' | 'datetime' | 'boolean' | 'text' | 'masked';

// ---- events ----------------------------------------------------------------------------------------------------

/**
 * One message of /vetoable/events (U3): ids, versions and types only. 'ready' starts a stream at its id; 'changeset' is a
 * transition; 'resync' asks to re-read everything open; 'evicted' ends this stream for good (poll instead); 'run' is the
 * designed run.updated signal (design §7), not sent by the server yet.
 */
export type StreamEvent =
  | { kind: 'ready'; seq: number }
  | { kind: 'change'; seq: number; type: string; changeSetId: string; version: number }
  | { kind: 'question'; seq: number; changeSetId: string }
  | { kind: 'run'; runId: string }
  | { kind: 'resync'; reason: string }
  | { kind: 'evicted' };

/** SSE event names of /vetoable/events (the `event:` field); ': ping' is a comment and never reaches a listener. */
export const STREAM_EVENT_NAMES = ['ready', 'changeset', 'question', 'run', 'resync', 'evicted'] as const;

/**
 * Query parameter for a resume when the reader cannot send Last-Event-ID (a new EventSource after the old one gave up).
 * The server reads it (the header wins if both are sent); the client still re-reads everything open after `ready`.
 */
export const RESUME_QUERY = 'lastEventId';

export * from './shapes-windows.js';
