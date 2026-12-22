// In-browser fake of the sandbox host (samples/Vetoable.Sandbox). It keeps
// its data in the server's wire shapes and passes every answer through the
// same normalize functions as the HTTP client, so mock mode exercises the
// real mapping. Timing follows the scripted agent: steps 400 ms apart, the
// proposal ~2.6 s and the reply ~3.4 s after the complaint.
// Selected with ?mock=1 or VITE_MOCK=1. Nothing here talks to a network.
//
// Split by resource (review §7): mock/data.ts (seed, wire helpers, agent model), mock/chat.ts (reading the chat),
// mock/store.ts (the cell's state and plumbing), mock/assistant.ts (chat, complaints, the scripted run),
// mock/decisions.ts (approve, reject, withdraw, take back), mock/breakit.ts (trick, reveal, meanwhile, tamper, verify).
// This file is the SandboxApi facade: reads here, everything else delegated.
import type {
  ChatAnswer,
  AgentChangeSetView,
  AgentModel,
  AgentRun,
  ChangeSet,
  HistoryEntry,
  MeanwhileResult,
  NewComplaint,
  OrderDetail,
  PersonId,
  RevealResult,
  SandboxApi,
  SandboxState,
  Session,
  Snippet,
  StreamHandle,
  StreamHandlers,
  TamperResult,
  TrickResult,
  VerifyResult,
} from './types';
import {
  normalizeAgentModel,
  normalizeAgentRun,
  normalizeAgentView,
  normalizeChangeSet,
  normalizeHistory,
  normalizeOrderDetail,
  normalizeSession,
  normalizeSnippets,
  normalizeState,
} from './normalize';
import snippetsJson from '../snippets.json';
import { AGENT_MODEL, PEOPLE, feedView, row, type MockOptions, type W } from './mock/data';
import { MockStore } from './mock/store';
import { libraryEventSource, libraryFetch } from './mock/library';
import type { EventSourceFactory } from '@vetoable/client';
import * as assistant from './mock/assistant';
import * as decisions from './mock/decisions';
import * as breakit from './mock/breakit';

export { fakeHash, requiredApprovals, TRICK_TEXT, REVEAL_TEXT, type MockOptions } from './mock/data';
export { readChat, NOT_ENGLISH_REPLY, NOT_UNDERSTOOD_REPLY, ASK_WHICH_REPLY, type ChatReading } from './mock/chat';

export class MockSandboxApi implements SandboxApi {
  readonly mode = 'mock' as const;
  private readonly st: MockStore;

  constructor(opts: MockOptions = {}) {
    this.st = new MockStore(opts);
  }

  /** The cell's store, for the library's fetch-level mock (mock/library.ts): the library's windows on the same data. */
  get store(): MockStore {
    return this.st;
  }

  /** How the library's windows reach this mock as `person`: no server, the same store (mock mode only). */
  libraryTransport(person: PersonId): { fetch: typeof fetch; eventSource: EventSourceFactory } {
    return { fetch: libraryFetch(this.st, person), eventSource: libraryEventSource(this.st, person) };
  }

  /** Tests switch this off to see the library's 403 csrf-header-missing. */
  get sendsCsrfHeader(): boolean {
    return this.st.sendsCsrfHeader;
  }
  set sendsCsrfHeader(on: boolean) {
    this.st.sendsCsrfHeader = on;
  }

  // ---- session & reads --------------------------------------------------------------

  async createSession(): Promise<Session> {
    await this.st.wait();
    return normalizeSession(this.st.sessionWire(true));
  }


  async reset(opts: { replay?: boolean } = {}): Promise<Session> {
    await this.st.wait();
    for (const t of this.st.timers) clearTimeout(t);
    this.st.timers.clear();
    this.st.emit('cell', { reason: opts.replay ? 'replay' : 'reset' });
    this.st.seed();
    return normalizeSession(this.st.sessionWire(true));
  }

  async getState(): Promise<SandboxState> {
    await this.st.wait();
    return normalizeState({
      cellId: `mock-${this.st.run}-${this.st.cell}`,
      lastEventId: this.st.seq,
      currency: 'USD',
      people: PEOPLE,
      orders: this.st.orders.map(row),
      changesets: [...this.st.cards.values()].map((c) => this.st.withNow(c)),
      feed: this.st.feed.map(feedView).filter(Boolean),
      history: this.st.historyWire(),
    });
  }

  async order(orderId: number): Promise<OrderDetail> {
    await this.st.wait();
    return normalizeOrderDetail(this.st.findOrder(orderId));
  }

  async orderHistory(orderId: number): Promise<HistoryEntry[]> {
    await this.st.wait();
    return this.st.historyWire()
      .filter((h) => h.orderId === orderId)
      .map(normalizeHistory);
  }

  async changeset(id: string): Promise<ChangeSet> {
    await this.st.wait();
    return normalizeChangeSet(this.st.card(id));
  }

  async agentRun(complaintId: string): Promise<AgentRun> {
    await this.st.wait();
    const id = Number(complaintId);
    const complaint = this.st.feed.find((f) => f.lane === 'customer' && f.extra.complaintId === id);
    if (!complaint) throw this.st.problem(404, `There is no complaint ${complaintId} in this sandbox.`);
    return normalizeAgentRun({
      complaintId: String(id),
      orderId: complaint.extra.orderId,
      agent: 'Northwind Assistant',
      actingFor: 'Priya Raman',
      scriptedModel: true,
      steps: this.st.feed.filter((f) => f.lane !== 'customer' && f.lane !== 'email' && f.lane !== 'shop' && f.extra.complaintId === id).map(feedView),
    });
  }

  async snippets(): Promise<Snippet[]> {
    await this.st.wait();
    return normalizeSnippets(snippetsJson);
  }


  async agentModel(): Promise<AgentModel> {
    await this.st.wait();
    return normalizeAgentModel(AGENT_MODEL);
  }

  async changesetForAgent(id: string): Promise<AgentChangeSetView> {
    await this.st.wait();
    const card = this.st.card(id);
    const status = String(card.libraryStatus);
    const note = status === 'Pending' ? 'Waiting for human approval. You cannot approve it.' : null;
    const raw = JSON.stringify({
      changeSetId: id,
      status,
      requiredApprovals: card.required,
      approvals: (card.approvals as W[]).length,
      diff: {
        changes: (card.records as W[]).map((r) => ({ entity: r.entity, key: r.key, fields: r.fields })),
        effectKinds: ['email'],
      },
      note,
    });
    return normalizeAgentView({ id, title: card.title, status: card.status, records: card.records, effects: ['email'], note, raw });
  }

  // ---- writes, delegated by resource ----------------------------------------------------

  chat(orderId: number, text: string): Promise<ChatAnswer> {
    return assistant.chat(this.st, orderId, text);
  }
  fileComplaint(c: NewComplaint): Promise<{ complaintId: string }> {
    return assistant.fileComplaint(this.st, c);
  }
  approve(id: string, as: PersonId, version: number | null = null): Promise<void> {
    return decisions.approve(this.st, id, as, version);
  }
  reject(id: string, as: PersonId, reason: string, version: number | null = null): Promise<void> {
    return decisions.reject(this.st, id, as, reason, version);
  }
  withdraw(id: string, as: PersonId, version: number | null = null): Promise<void> {
    return decisions.withdraw(this.st, id, as, version);
  }
  takeBack(id: string, as: PersonId, version: number | null = null): Promise<void> {
    return decisions.takeBack(this.st, id, as, version);
  }
  breakTrick(): Promise<TrickResult> {
    return breakit.breakTrick(this.st);
  }
  breakReveal(): Promise<RevealResult> {
    return breakit.breakReveal(this.st);
  }
  meanwhile(orderId: number, amount: number): Promise<MeanwhileResult> {
    return breakit.meanwhile(this.st, orderId, amount);
  }
  tamper(): Promise<TamperResult> {
    return breakit.tamper(this.st);
  }
  verify(): Promise<VerifyResult> {
    return breakit.verify(this.st);
  }

  openStream(handlers: StreamHandlers, lastEventId: number): StreamHandle {
    return this.st.openStream(handlers, lastEventId);
  }
}
