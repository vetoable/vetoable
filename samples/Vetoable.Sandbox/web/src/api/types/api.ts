// The stream and the client interface the HTTP client and the mock implement.
import type { AgentChangeSetView, ChangeSet } from './changes';
import type { AgentRun, ChatAnswer, FeedItem, HistoryEntry, NewComplaint, SandboxState } from './feed';
import type { AgentModel, MeanwhileResult, RevealResult, Snippet, TamperResult, TrickResult, VerifyResult } from './results';
import type { Money, Order, OrderDetail, PersonId, Session } from './shop';

// ---- stream ---------------------------------------------------------------

export type StreamEvent =
  | { type: 'feed'; id: number; data: FeedItem }
  | { type: 'changeset'; id: number; data: ChangeSet }
  | { type: 'order'; id: number; data: Order }
  | { type: 'history'; id: number; data: HistoryEntry }
  | { type: 'cell'; id: number; data: { reason: 'reset' | 'replay' | 'expired' | 'evicted' | 'superseded' } }
  | { type: 'resync'; id: number; data: null };

/** reconnecting: down for 3 s, still trying · failed: gave up after a few tries · superseded: another tab of this sandbox took over. */
export type ConnectionState = 'connecting' | 'open' | 'reconnecting' | 'failed' | 'superseded';

export interface StreamHandlers {
  onEvent(e: StreamEvent): void;
  /** The server cannot replay from our last id: re-read /sandbox/state. */
  onResync(): void;
  /** Fires only after the link has been down for 3 s (and once when back). */
  onConnection(state: ConnectionState): void;
}

export interface StreamHandle {
  close(): void;
  /** Open again after "failed" or "superseded" (the visitor pressed the button). */
  reopen(): void;
  /** Continue from this id (after a state snapshot). */
  resumeFrom(lastEventId: number): void;
}

// ---- the client interface: real HTTP client and the mock implement it ------

export interface SandboxApi {
  readonly mode: 'live' | 'mock';
  createSession(): Promise<Session>;
  /** A fresh sandbox. replay: "Replay the story" - every tab of the old one hears it and starts the story (QA T3). */
  reset(opts?: { replay?: boolean }): Promise<Session>;
  /** Mock mode only: how the library's windows reach the in-browser fake as this person (no server). */
  libraryTransport?(person: PersonId): { fetch: typeof fetch; eventSource: import('@vetoable/client').EventSourceFactory };
  getState(): Promise<SandboxState>;
  order(orderId: number): Promise<OrderDetail>;
  orderHistory(orderId: number): Promise<HistoryEntry[]>;
  changeset(changesetId: string): Promise<ChangeSet>;
  agentRun(complaintId: string): Promise<AgentRun>;
  snippets(): Promise<Snippet[]>;
  /** The shop chat: the server reads the message first and files a complaint only if the script understands it. */
  chat(orderId: number, text: string): Promise<ChatAnswer>;
  /** A complaint with a known amount (break-it set-ups and deep links), past the chat. */
  fileComplaint(c: NewComplaint): Promise<{ complaintId: string }>;
  /** Decisions send the version the person saw (If-Match "v{version}"); another version answers 412 version-mismatch. */
  approve(changesetId: string, as: PersonId, version: number | null): Promise<void>;
  reject(changesetId: string, as: PersonId, reason: string, version: number | null): Promise<void>;
  withdraw(changesetId: string, as: PersonId, version: number | null): Promise<void>;
  /** "Take back": the library's revert. Refused (422) for refunds: no undo is declared. */
  takeBack(changesetId: string, as: PersonId, version: number | null): Promise<void>;
  verify(): Promise<VerifyResult>;
  /** A colleague refunds by hand, bypassing Vetoable. */
  meanwhile(orderId: number, amount: Money): Promise<MeanwhileResult>;
  tamper(): Promise<TamperResult>;
  breakTrick(): Promise<TrickResult>;
  breakReveal(): Promise<RevealResult>;
  agentModel(): Promise<AgentModel>;
  changesetForAgent(changesetId: string): Promise<AgentChangeSetView>;
  /** cellId: the cell lastEventId belongs to (the server resyncs a cursor from another cell). */
  openStream(handlers: StreamHandlers, lastEventId: number, cellId?: string): StreamHandle;
}
