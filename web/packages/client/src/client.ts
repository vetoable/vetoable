// @vetoable/client: one per page and configuration (design §3, rule U4). A thin face over insides it never hands out
// (review E4-1): the transport and the cache live in #private fields, so neither the windows nor the gesture guard can
// reach a request sender or a cache writer. Reads are in ./reads.ts, writes in ./decisions.ts, live updates in ./live.ts.
import type { ChangeListener, ChangeReader } from './cache.js';
import { Core, type ClientOptions } from './core.js';
import { decide, propose } from './decisions.js';
import { Live } from './live.js';
import type { AgentProfile, AgentRun, ReviewRecord, ReviewRecordQuery, Settings, ChatMessage, Conversation, AgentRunQuery, AgentRunSummary, AgentView, AuditEntry, AuditQuery, AuditVerifyResult, Meta, RecordSummary } from './shapes.js';
import { getAgentView, listAgents } from './agents.js';
import { askQuestion, listQuestions, type QuestionTurn } from './questions.js';
import { listChatMessages, listConversations, sendChatMessage, startConversation, type ChatTurn, type ConversationSummary } from './chat.js';
import { getAgentRun, listAgentRuns } from './runs.js';
import { getReviewRecord } from './review.js';
import { getSettings } from './settings.js';
import { listAudit, recordHistory, recordSummary, verifyAudit, type RecordHistoryItem } from './records.js';
import { exportAudit, type AuditExport, type ExportRange, type ExportSink } from './export.js';
import { getChangeSet, listChangeSets, readMeta } from './reads.js';
import type { Change, ConnectionState, ListQuery, Page } from './types.js';

export { POLL_MS, STALE_AFTER_MS } from './live.js';
export type { ClientOptions } from './core.js';
export type { DecisionName } from './decisions.js';

export class VetoableClient {
  readonly #core: Core;
  readonly #live: Live;
  readonly #changes: ChangeReader;
  #meta: Promise<Meta | null> | null = null;

  constructor(opts: ClientOptions = {}) {
    this.#core = new Core(opts);
    this.#live = new Live(this.#core);
    this.#changes = this.#core.cache.reader();
  }

  get baseUrl(): string {
    return this.#core.transport.baseUrl;
  }

  /** A viewer (the read-only console): no window offers a write, and every write is refused before it is sent. */
  get readOnly(): boolean {
    return !!this.#core.opts.readOnly;
  }

  #viewer: VetoableClient | null = null;

  /**
   * The same server, sign-in and fetch, as a viewer (a read-only console inside a page that has a client): once per
   * client. Not one of the free members - the windows never reach it; their root does (base.ts).
   */
  asViewer(): VetoableClient {
    if (this.readOnly) return this;
    return (this.#viewer ??= new VetoableClient({ ...this.#core.opts, readOnly: true }));
  }

  /** The changes this client has read, as the server answered them: read-only. */
  get changes(): ChangeReader {
    return this.#changes;
  }

  get connection(): ConnectionState {
    return this.#live.connection;
  }

  // ---- reads ---------------------------------------------------------------------------------------------------------

  /** GET /meta: who I am and what the server offers; null while the server does not have it. Asked once. */
  meta(): Promise<Meta | null> {
    this.#meta ??= readMeta(this.#core).catch((e: unknown) => {
      this.#meta = null; // try again next time
      throw e;
    });
    return this.#meta;
  }

  listChangeSets(q: ListQuery = {}): Promise<Page<Change>> {
    return listChangeSets(this.#core, q);
  }

  getChangeSet(id: string): Promise<Change> {
    return getChangeSet(this.#core, id);
  }

  /** The record badge: open changes this person may see on the record (key as changes show it, see recordKey()). */
  recordSummary(entity: string, key: string): Promise<RecordSummary> {
    return recordSummary(this.#core, entity, key);
  }

  /** The record's changes, newest first, each with its audit entries. */
  recordHistory(entity: string, key: string, page: { cursor?: string | null; limit?: number } = {}): Promise<Page<RecordHistoryItem>> {
    return recordHistory(this.#core, entity, key, page);
  }

  /** The agent's runs this person may see, newest started first. */
  listAgentRuns(q: AgentRunQuery = {}): Promise<Page<AgentRunSummary>> {
    return listAgentRuns(this.#core, q);
  }

  /** One run and a page of its steps. */
  getAgentRun(id: string, page: { cursor?: string | null; limit?: number } = {}): Promise<AgentRun> {
    return getAgentRun(this.#core, id, page);
  }

  /** How the assistant is doing over a window (ADR 0024 step 1): the people who may see it; 403 for anyone else. */
  getReviewRecord(q: ReviewRecordQuery = {}): Promise<ReviewRecord> {
    return getReviewRecord(this.#core, q);
  }

  /** Every setting in force (ADR 0030 step 1): the people who may view settings; 403 for anyone else. Read-only. */
  getSettings(): Promise<Settings> {
    return getSettings(this.#core);
  }

  /** The agents' profiles (administrators). */
  listAgents(): Promise<AgentProfile[]> {
    return listAgents(this.#core);
  }

  /** What an agent sees acting for me, or - for administrators - for a person. */
  getAgentView(id: string, forWhom?: string | null): Promise<AgentView> {
    return getAgentView(this.#core, id, forWhom);
  }

  /** A page of a conversation's messages, oldest first. */
  /** My conversations, newest first (ADR 0016 §22); 404 from a server without the list yet. */
  listConversations(limit = 20): Promise<ConversationSummary[]> {
    return listConversations(this.#core, limit);
  }

  listChatMessages(id: string, page: { cursor?: string | null; limit?: number } = {}): Promise<Page<ChatMessage>> {
    return listChatMessages(this.#core, id, page);
  }

  /** A page of a change's questions, oldest first, each as this person may read it (ADR 0023). */
  listQuestions(id: string, page: { cursor?: string | null; limit?: number } = {}): Promise<Page<QuestionTurn>> {
    return listQuestions(this.#core, id, page);
  }

  listAudit(q: AuditQuery = {}): Promise<Page<AuditEntry>> {
    return listAudit(this.#core, q);
  }

  verifyAudit(changeSet?: string): Promise<AuditVerifyResult> {
    return verifyAudit(this.#core, changeSet);
  }

  /** The log as JSON lines, streamed into the sink as it comes; says whether the export is complete. Auditors only. */
  exportAudit(range: ExportRange, sink: ExportSink): Promise<AuditExport> {
    return exportAudit(this.#core, range, sink);
  }

  // ---- writes (windows: only inside withGesture, U10) ----------------------------------------------------------------

  approve(id: string, version: number, reason?: string | null): Promise<Change> {
    return decide(this.#core, 'approve', id, version, reason === undefined ? undefined : { reason });
  }

  reject(id: string, version: number, reason: string | null): Promise<Change> {
    return decide(this.#core, 'reject', id, version, { reason });
  }

  withdraw(id: string, version: number): Promise<Change> {
    return decide(this.#core, 'withdraw', id, version);
  }

  apply(id: string, version: number): Promise<Change> {
    return decide(this.#core, 'apply', id, version);
  }

  /** "Take back": proposes a new change that takes this applied one back; answers the new change. */
  revert(id: string, version: number): Promise<Change> {
    return decide(this.#core, 'revert', id, version);
  }

  propose(action: string, args: unknown): Promise<Change> {
    return propose(this.#core, action, args);
  }

  /** A new conversation with the built-in agent (the server picks audience and agent from who signed in). */
  startConversation(): Promise<Conversation> {
    return startConversation(this.#core);
  }

  /** One message to the agent: starts the conversation when conversationId is null, so one click is one write. */
  sendChatMessage(conversationId: string | null, text: string, clientMessageId: string): Promise<ChatTurn> {
    return sendChatMessage(this.#core, conversationId, text, clientMessageId);
  }

  /** One question about a change; answers when the assistant has. The same questionId again is the same turn. */
  askQuestion(id: string, questionId: string, text: string): Promise<QuestionTurn> {
    return askQuestion(this.#core, id, questionId, text);
  }

  // ---- live updates --------------------------------------------------------------------------------------------------

  /** Shows one change: calls back with every newer answer (or null when it is no longer this person's). */
  watch(id: string, listener: ChangeListener): () => void {
    const off = this.#core.cache.subscribe(id, listener);
    const release = this.#live.retain();
    return () => {
      off();
      release();
    };
  }

  /** A list window: called (debounced) whenever a list may have changed; it re-reads its first page. */
  onListsChanged(listener: () => void): () => void {
    const off = this.#core.onListsChanged(listener);
    const release = this.#live.retain();
    return () => {
      off();
      release();
    };
  }

  /** Someone asked about a change: called with its id (no text); re-read the thread with your own rights. */
  onQuestion(listener: (changeSetId: string) => void): () => void {
    const off = this.#core.onQuestion(listener);
    const release = this.#live.retain();
    return () => {
      off();
      release();
    };
  }

  onConnection(listener: (s: ConnectionState) => void): () => void {
    return this.#live.onConnection(listener);
  }

  /** Re-read every change a window shows and tell the lists. */
  refreshAll(): Promise<void> {
    return this.#live.refreshAll();
  }

  /** Stop the stream and timers. */
  close(): void {
    this.#live.close();
  }
}

// ---- one client per configuration ------------------------------------------------------------------------------------

let defaults: ClientOptions = {};
const shared = new Map<string, VetoableClient>();

/** Vetoable.configure({ baseUrl, auth }): the defaults of every window without its own <vetoable-root>. */
export function configure(opts: ClientOptions): void {
  defaults = { ...defaults, ...opts };
  for (const c of shared.values()) c.close();
  shared.clear();
}

/** The shared client for this base URL (with the configured sign-in): all windows with one configuration share it. */
export function getClient(baseUrl?: string | null): VetoableClient {
  const base = (baseUrl || defaults.baseUrl || '/vetoable').replace(/\/+$/, '');
  let c = shared.get(base);
  if (!c) shared.set(base, (c = new VetoableClient({ ...defaults, baseUrl: base })));
  return c;
}
