import { createContext, useContext, useEffect, useState } from 'react';
import type { ChangeSet, FeedItem, OrderDetail, SandboxState } from '../api/types';
import type { VisitorApi } from '../api/gesture';

export interface SandboxCtx {
  /** Guarded: writes need a person's gesture (api/gesture.ts). */
  api: VisitorApi;
  data: SandboxState;
  reload: () => Promise<unknown>;
}

export const SandboxContext = createContext<SandboxCtx | null>(null);

export function useSandboxCtx(): SandboxCtx {
  const ctx = useContext(SandboxContext);
  if (!ctx) throw new Error('SandboxContext missing');
  return ctx;
}

// Order pages (lines) are fetched once per cell; live numbers come from the stream.
const detailCache = new Map<string, Promise<OrderDetail>>();
export function clearOrderCache() {
  detailCache.clear();
}

export function useOrder(orderId: number): { detail: OrderDetail | null; live: SandboxState['orders'][number] | null } {
  const { api, data } = useSandboxCtx();
  const [detail, setDetail] = useState<OrderDetail | null>(null);
  useEffect(() => {
    const key = `${data.cellId}:${orderId}`;
    let p = detailCache.get(key);
    if (!p) {
      p = api.order(orderId);
      detailCache.set(key, p);
      p.catch(() => detailCache.delete(key));
    }
    let live = true;
    p.then((d) => live && setDetail(d), () => {});
    return () => {
      live = false;
    };
  }, [api, orderId, data.cellId]);
  const live = data.orders.find((o) => o.id === orderId) ?? null;
  return { detail, live };
}

export type Step = Extract<FeedItem, { kind: 'agentStep' }>;
export type Complaint = Extract<FeedItem, { kind: 'complaint' }>;
export type Email = Extract<FeedItem, { kind: 'email' }>;

export const isStep = (f: FeedItem): f is Step => f.kind === 'agentStep';
export const isComplaint = (f: FeedItem): f is Complaint => f.kind === 'complaint';
export const isEmail = (f: FeedItem): f is Email => f.kind === 'email';
/** A reply the customer sees in the chat (lane customer-chat:{complaintId}). */
export const isReply = (f: FeedItem): f is Step => isStep(f) && f.lane.startsWith('customer-chat:');

export interface ChatMessage {
  id: string;
  at: string;
  complaintId: string | null;
  from: 'customer' | 'assistant';
  text: string;
}

/** The chat: the customer's complaints and the assistant's replies, in order. */
export function chatMessages(data: SandboxState, complaintIds: Set<string>): ChatMessage[] {
  const out: ChatMessage[] = [];
  for (const f of data.feed) {
    if (isComplaint(f) && complaintIds.has(f.complaintId)) out.push({ id: f.id, at: f.at, complaintId: f.complaintId, from: 'customer', text: f.text });
    else if (isReply(f) && f.complaintId && complaintIds.has(f.complaintId)) out.push({ id: f.id, at: f.at, complaintId: f.complaintId, from: 'assistant', text: f.text });
  }
  return out;
}

/** The change the assistant proposed for a complaint, if any. */
export function changesetFor(data: SandboxState, complaintId: string | null) {
  if (!complaintId) return null;
  const step = data.feed.find((f): f is Step => isStep(f) && f.complaintId === complaintId && f.step === 'proposed' && !!f.changesetId);
  return step ? (data.changesets.find((c) => c.id === step.changesetId) ?? null) : null;
}

/**
 * A waiting change keeps its diff as proposed. The server marks fields whose data moved since ("now"); the stream may bring
 * the order's new numbers before the change itself is re-sent, so the client also fills "now" from the live order (QA B4).
 */
export function withLiveNow(cs: ChangeSet, orders: SandboxState['orders']): ChangeSet {
  if (cs.status !== 'waiting') return cs;
  const records = cs.records.map((r) => {
    const order = r.entity === 'Order' && r.key ? orders.find((o) => String(o.id) === r.key) : undefined;
    if (!order) return r;
    const live: Record<string, string | number> = { Refunded: order.refunded, Status: order.status };
    return {
      ...r,
      fields: r.fields.map((f) =>
        f.field in live && f.now == null && String(live[f.field]) !== String(f.before) ? { ...f, now: live[f.field]! } : f,
      ),
    };
  });
  return { ...cs, records };
}
