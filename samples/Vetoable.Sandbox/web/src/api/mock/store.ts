/** The mock cell: its state and the plumbing every resource uses (stream, feed, cards, audit, timing, problems). */
import type { StreamEvent, StreamHandle, StreamHandlers } from '../types';
import { ApiError } from '../client';
import { parseStreamEvent } from '../stream';
import {
  CUSTOMERS, EVENT_WORDS, GENESIS, PEOPLE, SEED, fakeHash, feedView, round2, usd, who,
  type Audit, type FeedRow, type MockOptions, type OrderW, type Pending, type W,
} from './data';

export class MockStore {
  speed: number;
  latency: number;
  now: () => number;

  cell = 0;
  seq = 0;
  log: StreamEvent[] = [];
  subs = new Set<StreamHandlers>();
  timers = new Set<ReturnType<typeof setTimeout>>();

  orders: OrderW[] = [];
  cards = new Map<string, W>();
  pending = new Map<string, Pending>();
  /** The shop's refunds by order line (Refund.OrderLineId). */

  feed: FeedRow[] = [];
  audit: Audit[] = [];
  complaints = 0;
  refundNo = 0;
  csCount = 0;

  constructor(opts: MockOptions = {}) {
    this.speed = opts.speed ?? 1;
    this.latency = opts.latency ?? 120;
    this.now = opts.now ?? (() => Date.now());
    this.seed();
  }


  sessionWire(created: boolean): W {
    return { cellId: `mock-${this.run}-${this.cell}`, created, expired: false, idleMinutes: 60, currency: 'USD', people: PEOPLE };
  }


  readonly run = Math.random().toString(36).slice(2, 8);

  openStream(handlers: StreamHandlers, lastEventId: number): StreamHandle {
    this.subs.add(handlers);
    let from = lastEventId;
    queueMicrotask(() => {
      for (const e of this.log) if (e.id > from && this.subs.has(handlers)) handlers.onEvent(structuredClone(e));
    });
    return {
      close: () => {
        this.subs.delete(handlers);
      },
      resumeFrom: (id: number) => {
        from = id;
      },
      reopen: () => {
        this.subs.add(handlers);
      },
    };
  }

  seed(): void {
    this.cell++;
    let lineId = 0;
    this.orders = SEED.map((o) => {
      const c = CUSTOMERS[o.customerId - 1]!;
      const lines = o.lines.map(([product, quantity, amount]) => ({ id: ++lineId, product, quantity, amount, refunded: 0 }));
      return {
        id: o.id,
        customerId: c.id,
        customer: c.company,
        contact: c.contact,
        orderedOn: o.on,
        total: round2(lines.reduce((s, l) => s + l.amount, 0)),
        refunded: 0,
        status: 'Shipped',
        refundedOnOrder: 0,
        lines,
      };
    });
    this.cards.clear();
    this.pending.clear();
    this.feed = [];
    this.audit = [];
    this.log = [];
    this.complaints = 0;
    this.refundNo = 0;
  }

  /** The stream carries wire JSON; it is parsed exactly like a real SSE frame. */
  emit(type: string, data: unknown): void {
    const id = ++this.seq;
    const event = parseStreamEvent(type, id, JSON.stringify(data));
    if (!event) return;
    if (type !== 'cell') this.log.push(event);
    for (const s of [...this.subs]) s.onEvent(structuredClone(event));
  }

  addFeed(lane: string, kind: string, text: string, extra: W): void {
    const item: FeedRow = { seq: this.feed.length + 1, at: this.iso(), lane, kind, text, extra };
    this.feed.push(item);
    const view = feedView(item);
    if (view) this.emit('feed', view);
  }

  notify(complaintId: number | null, orderId: number, msg: string): void {
    if (complaintId == null) return;
    this.later(1400, () =>
      this.addFeed('agent', 'reply', msg, { complaintId, orderId, lane: `customer-chat:${complaintId}`, outcome: 'answer', scripted: false }),
    );
  }

  card(id: string): W {
    const c = this.cards.get(id);
    if (!c) throw this.problem(404, `Change ${id} does not exist in this sandbox.`);
    return c;
  }

  publishCard(id: string, event: string): void {
    const card = this.card(id);
    const waiting = card.status === 'waiting';
    const approved = new Set((card.approvals as W[]).map((a) => a.by));
    card.people = PEOPLE.map((p) => ({
      id: p.id,
      canApprove: waiting && p.mayApprove && !approved.has(p.id),
      canWithdraw: waiting && p.id === 'priya',
      // A refund emailed the customer, so nobody is offered Take back (QA M1); other changes: approvers may ask.
      canRevert: card.status === 'applied' && p.mayApprove && !card.noTakeBack,
    }));
    this.emit('changeset', { ...this.withNow(card), event });
  }

  /**
   * A waiting card keeps the diff as proposed; where the row it writes moved since, the field carries its value now (server
   * B4) and the card is out of date (N2). Each refund writes its own row: the item's line, or the order's refundedOnOrder.
   */
  withNow(card: W): W {
    if (card.status !== 'waiting') return { ...card, outOfDate: false };
    const order = this.orders.find((o) => o.id === card.orderId);
    if (!order) return card;
    const live = (r: W): W | null =>
      r.entity === 'Order' && r.key === String(order.id)
        ? { RefundedOnOrder: order.refundedOnOrder }
        : r.entity === 'OrderLine'
          ? (() => {
              const line = order.lines.find((l) => String(l.id) === r.key);
              return line ? { Refunded: line.refunded } : null;
            })()
          : null;
    let moved = false;
    const records = (card.records as W[]).map((r) => {
      const now = live(r);
      if (!now) return r;
      return {
        ...r,
        fields: (r.fields as W[]).map((f) => {
          if (!(String(f.field) in now) || now[f.field as string] === f.before) return f;
          moved = true;
          return { ...f, now: now[f.field as string] };
        }),
      };
    });
    return { ...card, records, outOfDate: moved };
  }

  writeAudit(changeSetId: string, event: string, actor: string, payload: W): void {
    const chain = this.audit.filter((a) => a.changeSetId === changeSetId);
    const prevHash = chain.length ? chain[chain.length - 1]!.hash : GENESIS;
    const seq = this.audit.length + 1;
    const atUtc = this.iso();
    const hash = fakeHash(JSON.stringify({ seq, changeSetId, event, actor, atUtc, payload, prevHash }));
    this.audit.push({ seq, changeSetId, event, actor, atUtc, payload, prevHash, hash, signedActor: actor });
    const entry = this.historyWire().find((h) => h.id === `audit-${seq}`);
    if (entry) this.emit('history', entry);
  }

  addHistoryFor(f: FeedRow): void {
    const entry = this.historyWire().find((h) => h.id === `feed-${f.seq}`);
    if (entry) this.emit('history', entry);
  }

  brokenSeqs(): Map<string, number> {
    const broken = new Map<string, number>();
    for (const a of this.audit) {
      if (broken.has(a.changeSetId)) continue;
      const hash = fakeHash(JSON.stringify({ seq: a.seq, changeSetId: a.changeSetId, event: a.event, actor: a.actor, atUtc: a.atUtc, payload: a.payload, prevHash: a.prevHash }));
      if (hash !== a.hash) broken.set(a.changeSetId, a.seq);
    }
    return broken;
  }

  /** History as the server builds it: shop/customer/email lines from the feed + every audit entry, in time order. */
  historyWire(): (W & { id: string; orderId: number | null })[] {
    const title = (id: unknown) => (typeof id === 'string' ? ((this.cards.get(id)?.title as string | undefined) ?? null) : null);
    const orderOf = (id: unknown) => (typeof id === 'string' ? ((this.cards.get(id)?.orderId as number | undefined) ?? null) : null);
    const rows: (W & { id: string; orderId: number | null; at: string; seq: number })[] = this.feed
      .filter((f) => f.lane === 'customer' || f.lane === 'email' || f.lane === 'shop')
      .map((f) => ({
        id: `feed-${f.seq}`,
        at: f.at,
        seq: 0,
        kind: f.lane === 'email' ? 'email' : 'shop',
        text:
          f.lane !== 'customer'
            ? f.text
            : Number(f.extra.amount) > 0
              ? `Customer complained about order ${f.extra.orderId}: "${f.text}" (asks ${usd(Number(f.extra.amount))})`
              : `Customer asked about order ${f.extra.orderId}: "${f.text}"`,
        changesetId: (f.extra.changeSetId as string | undefined) ?? null,
        audit: null,
        raw: null,
        orderId: (f.extra.orderId as number | undefined) ?? orderOf(f.extra.changeSetId),
        change: title(f.extra.changeSetId),
      }));
    const broken = this.brokenSeqs();
    for (const a of this.audit) {
      const t = title(a.changeSetId);
      const text =
        a.event === 'Proposed'
          ? `${a.actor.endsWith(' via assistant') ? 'Northwind Assistant for ' + who(a.actor.split(' ')[0]!) : who(a.actor)} proposed: ${t}`
          : a.event === 'Stale'
            ? 'Stale: the data moved, nothing was applied'
            : `${who(a.actor)} ${EVENT_WORDS[a.event] ?? a.event.toLowerCase()}`;
      rows.push({
        id: `audit-${a.seq}`,
        at: a.atUtc,
        seq: a.seq,
        kind: 'change',
        text,
        changesetId: a.changeSetId,
        audit: { seq: a.seq, hash: a.hash, prev: a.prevHash === GENESIS ? null : a.prevHash },
        raw: { seq: a.seq, changeSetId: a.changeSetId, event: a.event, actor: a.actor, atUtc: a.atUtc, payload: a.payload, prevHash: a.prevHash, hash: a.hash },
        tampered: broken.get(a.changeSetId) === a.seq,
        orderId: orderOf(a.changeSetId),
        change: t,
      });
    }
    return rows.sort((x, y) => (x.at < y.at ? -1 : x.at > y.at ? 1 : x.seq - y.seq)).map(({ seq: _s, ...r }) => r);
  }

  later(ms: number, fn: () => void): void {
    const t = setTimeout(() => {
      this.timers.delete(t);
      fn();
    }, ms * this.speed);
    this.timers.add(t);
  }

  wait(): Promise<void> {
    if (this.latency <= 0) return Promise.resolve();
    return new Promise((r) => setTimeout(r, this.latency));
  }

  findOrder(id: number): OrderW {
    const o = this.orders.find((x) => x.id === id);
    if (!o) throw this.problem(404, `Order ${id} does not exist.`);
    return o;
  }

  newId(): string {
    const n = (++this.csCount).toString(16).padStart(12, '0');
    return `0000${this.cell.toString(16).padStart(4, '0')}-0000-4000-8000-${n}`;
  }

  iso(): string {
    return new Date(this.now()).toISOString();
  }

  problem(status: number, detail: string, code?: string): ApiError {
    const titles: Record<number, string> = { 400: 'Bad Request', 403: 'Forbidden', 404: 'Not Found', 409: 'Conflict', 412: 'Precondition Failed', 422: 'Unprocessable Entity' };
    const codes: Record<number, string> = { 400: 'bad-request', 401: 'unauthenticated', 403: 'forbidden', 404: 'not-found', 409: 'conflict', 412: 'version-mismatch', 422: 'refused' };
    return new ApiError({ status, title: titles[status] ?? 'Error', detail, code: code ?? codes[status] });
  }

  /**
   * The library's CSRF rule (ADR 0015 §4): a write without X-Vetoable-Request is 403 csrf-header-missing. The mock has no
   * headers; tests switch `sendsCsrfHeader` off to see the answer the real API gives.
   */
  sendsCsrfHeader = true;
  csrf(): void {
    if (!this.sendsCsrfHeader)
      throw this.problem(403, 'Send the header X-Vetoable-Request: 1 with every write that is not authenticated by a Bearer token.', 'csrf-header-missing');
  }

  /** If-Match: a decision on another version than the person saw is 412 version-mismatch (ADR 0015 §5). */
  ifMatch(card: W, version: number | null): void {
    if (version != null && version !== card.version)
      throw this.problem(412, 'This change moved on since you saw it; nothing was done. Here is how it is now.', 'version-mismatch');
  }
}
