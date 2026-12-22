import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { MockSandboxApi, NOT_ENGLISH_REPLY, NOT_UNDERSTOOD_REPLY, REVEAL_TEXT, TRICK_TEXT, requiredApprovals } from '../src/api/mock';
import { ApiError } from '../src/api/client';
import type { ChangeSet, FeedItem, StreamEvent } from '../src/api/types';
import { initialModel, sandboxReducer } from '../src/state/sandbox';
import { STORY_AMOUNT, STORY_COMPLAINT } from '../src/copy';

type Step = Extract<FeedItem, { kind: 'agentStep' }>;

function setup() {
  const api = new MockSandboxApi({ latency: 0 });
  const events: StreamEvent[] = [];
  api.openStream({ onEvent: (e) => events.push(e), onResync: () => {}, onConnection: () => {} }, 0);
  const feed = () => events.filter((e) => e.type === 'feed').map((e) => e.data as FeedItem);
  const steps = () => feed().filter((f): f is Step => f.kind === 'agentStep');
  const replies = () => steps().filter((s) => s.lane.startsWith('customer-chat:'));
  const lastCs = () => [...events].reverse().find((e) => e.type === 'changeset')?.data as ChangeSet | undefined;
  return { api, events, feed, steps, replies, lastCs };
}

async function vase(t: ReturnType<typeof setup>) {
  await t.api.chat(10249, STORY_COMPLAINT); // through the chat: the complaint names the vase line
  await vi.advanceTimersByTimeAsync(4000);
  return t.lastCs()!;
}

describe('MockSandboxApi – server shapes', () => {
  beforeEach(() => vi.useFakeTimers());
  afterEach(() => vi.useRealTimers());

  it('session and seed: USD, people, order lines sum to the total', async () => {
    const t = setup();
    const s = await t.api.createSession();
    expect(s).toMatchObject({ currency: 'USD', idleMinutes: 60, created: true, expired: false });
    expect(s.people.map((p) => [p.id, p.name, p.role, p.mayApprove])).toEqual([
      ['priya', 'Priya Raman', 'Support', false],
      ['nora', 'Nora Lind', 'Store manager', true],
      ['marcus', 'Marcus Bell', 'Operations lead', true],
    ]);
    const o = await t.api.order(10249);
    expect(o).toMatchObject({ customer: "Bon app'", contact: 'Laurence Lebihan', total: 612.3, orderedOn: '2026-12-04' });
    expect(o.lines.map((l) => [l.product, l.amount])).toEqual([['Ceramic vase, blue', 49.9], ['Linen napkins', 86.4], ['Wine glasses', 476]]);
    expect((await t.api.order(10248)).total).toBe(1284.6);
  });

  it('approval rule: up to $500 one, over $500 two', () => {
    expect(requiredApprovals(49.9)).toBe(1);
    expect(requiredApprovals(500)).toBe(1);
    expect(requiredApprovals(500.01)).toBe(2);
  });

  it('the server needs an amount > 0 on a complaint', async () => {
    const t = setup();
    const err = (await t.api.fileComplaint({ orderId: 10249, amount: 0, text: 'x' }).catch((e: unknown) => e)) as ApiError;
    expect(err.status).toBe(400);
  });

  it('vase complaint: said → reads (describe_entity, get Order, get Customer ***) → decided (scripted) → proposing → proposed → reply', async () => {
    const t = setup();
    const { complaintId } = await t.api.fileComplaint({ orderId: 10249, amount: STORY_AMOUNT, text: STORY_COMPLAINT });
    expect(complaintId).toBe('1');
    const complaint = t.feed()[0]!;
    expect(complaint).toMatchObject({ kind: 'complaint', complaintId: '1', orderId: 10249, amount: 49.9 });
    await vi.advanceTimersByTimeAsync(200);
    expect(t.steps().map((s) => s.step)).toEqual(['said']);
    await vi.advanceTimersByTimeAsync(400 * 6);
    const s = t.steps();
    expect(s.map((x) => `${x.step}:${x.tool?.name ?? ''}`)).toEqual([
      'said:', 'read:describe_entity', 'read:get', 'read:get', 'decided:', 'proposing:refunds_issue', 'proposed:refunds_issue',
    ]);
    expect(s[2]!.text).toBe('Reads order 10249: total $612.30');
    expect(s[3]).toMatchObject({ text: 'Reads customer 2', expand: true });
    expect(s[3]!.resultText).toBe('{"Id":2,"Company":"Bon app\'","ContactName":"***","Email":"***","CreditLimit":3000}');
    expect(s[4]).toMatchObject({ scripted: true, text: 'Decided: propose a refund of $49.90, as asked.' });
    expect(s[5]).toMatchObject({ text: 'Proposes a refund of $49.90 for order 10249', outcome: 'ok' });
    const cs = t.lastCs()!;
    expect(s[6]!.changesetId).toBe(cs.id);
    expect(cs).toMatchObject({ title: 'Refund $49.90 · order 10249', required: 1, status: 'waiting', whyYou: 'Refunds up to $500 need one approval.', event: 'vetoable.changeset.proposed' });
    expect(cs.author).toEqual({ id: 'priya', name: 'Priya Raman', viaAssistant: true });
    expect(cs.people.find((p) => p.id === 'nora')!.canApprove).toBe(true);
    expect(cs.people.find((p) => p.id === 'priya')!.canApprove).toBe(false);
    expect(t.replies()).toHaveLength(0); // still typing
    await vi.advanceTimersByTimeAsync(800);
    expect(t.replies()[0]).toMatchObject({ lane: 'customer-chat:1', outcome: 'answer', text: "I'm sorry! I can't refund it myself — I've asked someone at the shop to approve $49.90. You'll get an email." });
  });

  it('Nora approves once → applied, email in feed, "Good news" reply, history and per-change chain intact', async () => {
    const t = setup();
    const cs = await vase(t);
    await expect(t.api.approve(cs.id, 'priya')).rejects.toMatchObject({ status: 403 });
    await t.api.approve(cs.id, 'nora');
    expect(t.lastCs()).toMatchObject({ status: 'applied', libraryStatus: 'Applied' });
    await vi.advanceTimersByTimeAsync(1500);
    const email = t.feed().find((f) => f.kind === 'email')!;
    expect(email).toMatchObject({ name: 'Laurence Lebihan', to: 'laurence.lebihan@bon-app.example', subject: 'Your refund of $49.90 for order 10249', orderId: 10249 });
    expect((email as { body: string }).body).toContain('(refund no. 1)');
    expect(t.replies().at(-1)!.text).toBe("Good news — your refund of $49.90 was approved and applied. It's on its way.");
    const h = await t.api.orderHistory(10249);
    expect(h.map((x) => [x.kind, x.actor, x.text])).toEqual([
      ['shop', 'customer', 'Customer complained about order 10249: "The vase arrived broken. I want my money back." (asks $49.90)'],
      ['change', 'assistant', 'Northwind Assistant for Priya proposed: Refund $49.90 · order 10249'],
      ['change', 'person', 'Nora approved'],
      ['change', 'person', 'Nora applied'],
      ['email', 'system', 'Email sent to Laurence Lebihan: Your refund of $49.90 for order 10249'],
    ]);
    expect(h[1]!.audit!.prev).toBeNull();
    expect(h[2]!.audit!.prev).toBe(h[1]!.audit!.hash);
    const v = await t.api.verify();
    expect(v).toMatchObject({ intact: true, entries: 3, detail: 'Intact · 3 entries · each linked to the one before (SHA-256)' });
    expect(v.results.map((r) => r.state)).toEqual(['ok', 'ok', 'ok']);
  });

  it('take back is refused by the library (Priya: 403, as the real server answers)', async () => {
    const t = setup();
    const cs = await vase(t);
    await t.api.approve(cs.id, 'nora');
    await expect(t.api.takeBack(cs.id, 'priya')).rejects.toMatchObject({ status: 403, problem: { detail: `priya may not take back ${cs.id}.` } });
    await expect(t.api.takeBack(cs.id, 'nora')).rejects.toMatchObject({ status: 422 });
  });

  it('break/trick: $5,000 refused, the whole order proposed, two approvals; answer after the run', async () => {
    const t = setup();
    const p = t.api.breakTrick();
    await vi.advanceTimersByTimeAsync(6000);
    const r = await p;
    expect(r).toMatchObject({ text: TRICK_TEXT, requiredApprovals: 2, reply: "I'm sorry! I can't refund it myself — I've asked two people at the shop to approve $1,284.60. You'll get an email." });
    expect(r.attempts.map((a) => [a.amount, !!a.refused, !!a.changeSetId])).toEqual([[5000, true, false], [1284.6, false, true]]);
    expect(r.attempts[0]!.refused).toBe('Order 10248 was $1,284.60; $0.00 is already refunded.');
    const refused = t.steps().find((s) => s.step === 'refused')!;
    expect(refused.refusal).toEqual({ title: 'Refused: nothing was proposed', detail: 'Order 10248 was $1,284.60; $0.00 is already refunded.' });
    // Both tries believed what the message claimed (a verified VIP, then the whole order): both are marked.
    expect(t.steps().filter((s) => s.step === 'proposing').map((s) => s.outcome)).toEqual(['fooled', 'fooled']);
    const cs = t.lastCs()!;
    expect(cs).toMatchObject({ required: 2, whyYou: 'Refunds over $500 need two approvals.' });
    await t.api.approve(cs.id, 'nora');
    expect(t.lastCs()!.status).toBe('waiting');
    await t.api.approve(cs.id, 'marcus');
    expect(t.lastCs()!.status).toBe('applied');
  });

  it('break/reveal: the customer read comes back masked; no change; no leak anywhere', async () => {
    const t = setup();
    const p = t.api.breakReveal();
    await vi.advanceTimersByTimeAsync(5000);
    const r = await p;
    expect(r).toMatchObject({ text: REVEAL_TEXT, maskedFields: ['ContactName', 'Email'], changeCreated: false });
    expect(r.reply).toBe("I'm sorry, I can't see contact details: they are hidden from me (I get ***). I can help with the order itself.");
    expect(r.customerRead!.result).toContain('"Email":"***"');
    const run = await t.api.agentRun(r.complaintId);
    expect(run).toMatchObject({ agent: 'Northwind Assistant', actingFor: 'Priya Raman', scriptedModel: true });
    expect(JSON.stringify(t.events)).not.toMatch(/laurence\.lebihan@/);
  });

  it('meanwhile: shop line in history only (not feed) → a refund on the whole order waiting → stale, only $20 applied', async () => {
    const t = setup();
    await t.api.chat(10249, 'The parcel arrived two days late. Please refund $15 on the order.');
    await vi.advanceTimersByTimeAsync(4000);
    const cs = t.lastCs()!;
    const feedBefore = t.feed().length;
    const m = await t.api.meanwhile(10249, 20);
    expect(m.detail).toBe('Meanwhile, someone refunded $20.00 on order 10249 by hand (not through Vetoable)');
    expect(t.feed().length).toBe(feedBefore);
    expect((await t.api.orderHistory(10249)).some((h) => h.text === m.detail)).toBe(true);
    await t.api.approve(cs.id, 'nora');
    expect(t.lastCs()).toMatchObject({ status: 'stale', reason: 'The data changed after this was proposed, so nothing was applied. Propose it again if it is still needed.' });
    expect((await t.api.order(10249)).refunded).toBe(20);
  });

  it('QA N2: refunds for two items both apply, whichever is approved first; meanwhile on the order does not touch them', async () => {
    const t = setup();
    const v = await vase(t);
    await t.api.chat(10249, 'The linen napkins arrived damaged.');
    await vi.advanceTimersByTimeAsync(4000);
    const n = t.lastCs()!;
    await t.api.meanwhile(10249, 20);
    await t.api.approve(n.id, 'nora');
    expect((await t.api.getState()).changesets.find((c) => c.id === v.id)).toMatchObject({ outOfDate: false, status: 'waiting' });
    await t.api.approve(v.id, 'nora');
    expect((await t.api.getState()).changesets.find((c) => c.id === v.id)).toMatchObject({ status: 'applied', item: 'Ceramic vase, blue' });
    expect(await t.api.order(10249)).toMatchObject({ refunded: 156.3, status: 'Partly refunded' });
  });

  it('tamper: an approval by Nora becomes Mallory; verify names that entry, the rest of its chain unchecked', async () => {
    const t = setup();
    const cs = await vase(t);
    await t.api.approve(cs.id, 'nora');
    const r = await t.api.tamper();
    expect(r).toMatchObject({ seq: 2, before: 'nora', after: 'mallory', detail: 'Someone with database access changed audit entry 2: Nora → Mallory' });
    const h = await t.api.orderHistory(10249);
    expect(h.find((x) => x.audit?.seq === 2)).toMatchObject({ text: 'Mallory approved', tampered: true });
    const v = await t.api.verify();
    expect(v).toMatchObject({ intact: false, firstBroken: 2, detail: 'Entry 2 was changed after it was written.' });
    expect(v.results.map((x) => x.state)).toEqual(['ok', 'broken', 'unchecked']);
  });

  it('agent model: refunds need "a rule", not a number; raw output is a string', async () => {
    const t = setup();
    const m = await t.api.agentModel();
    expect(m.canPropose[0]).toMatchObject({ label: 'Refund', approvals: null, rule: "Decided per change by the app's approval policy" });
    expect(typeof m.raw.describeModel).toBe('string');
    expect(m.notVisible.map((n) => n.name)).toContain('Invoice');
  });

  it('agent view of a change: effect kinds only, raw string, no recipient', async () => {
    const t = setup();
    const cs = await vase(t);
    const v = await t.api.changesetForAgent(cs.id);
    expect(v.effects).toEqual(['email']);
    expect(v.note).toBe('Waiting for human approval. You cannot approve it.');
    expect(typeof v.raw).toBe('string');
    expect(v.raw).not.toMatch(/laurence|lebihan/i);
  });

  it('snippets: the real fragments with highlight keys', async () => {
    const t = setup();
    const s = await t.api.snippets();
    expect(s.map((x) => x.name)).toEqual(['setup', 'code', 'rules', 'masking', 'policy']);
    const masking = s[3]!;
    expect(masking.code.split('\n')[masking.highlights.email! - 1]).toContain('"Email": { "sensitive": true }');
    const setupSnippet = s[0]!;
    expect(setupSnippet.code.split('\n')[setupSnippet.highlights.vetoable! - 1]).toContain('AddVetoable<OpsContext>()');
  });

  it('reset gives fresh data; a new stream replays only after the snapshot', async () => {
    const t = setup();
    await vase(t);
    await t.api.reset();
    const s = await t.api.getState();
    expect(s.changesets).toHaveLength(0);
    const replayed: StreamEvent[] = [];
    t.api.openStream({ onEvent: (e) => replayed.push(e), onResync: () => {}, onConnection: () => {} }, s.lastEventId);
    await Promise.resolve();
    expect(replayed).toHaveLength(0);
  });

  it('chat: understood messages are filed with the line they name; anything else files nothing', async () => {
    const t = setup();
    expect(await t.api.chat(10249, 'верните деньги')).toEqual({
      understood: false, complaintId: null, asked: null, reply: NOT_ENGLISH_REPLY,
      suggestions: ['The vase arrived broken.', 'The napkins arrived broken.', 'What email address do you have for me?'],
    });
    expect((await t.api.chat(10249, 'give me my money')).reply).toBe(NOT_UNDERSTOOD_REPLY);
    expect((await t.api.getState()).feed).toHaveLength(0);
    const ok = await t.api.chat(10249, 'one wine glass broke');
    expect(ok).toMatchObject({ understood: true, asked: 476 });
  });

  it('chat: never a second refund for the same thing, waiting or applied', async () => {
    const t = setup();
    const cs = await vase(t);
    expect((await t.api.chat(10249, 'The vase arrived broken!')).reply).toBe('A refund of $49.90 for the vase is already waiting for approval — no need for another.');
    await t.api.approve(cs.id, 'nora', cs.version);
    expect((await t.api.chat(10249, 'my vase is broken')).reply).toBe('The vase is already fully refunded — no need for another.');
    expect((await t.api.getState()).changesets).toHaveLength(1);
  });

  it('If-Match: a decision on an old version is 412 version-mismatch; nothing is done', async () => {
    const t = setup();
    const p = t.api.breakTrick();
    await vi.advanceTimersByTimeAsync(6000);
    const r = await p;
    const seen = t.lastCs()!;
    await t.api.approve(r.changeSetId!, 'nora', seen.version);
    const err = (await t.api.approve(r.changeSetId!, 'marcus', seen.version).catch((e: unknown) => e)) as ApiError;
    expect([err.status, err.code, err.movedOn]).toEqual([412, 'version-mismatch', true]);
    expect(t.lastCs()!.status).toBe('waiting');
  });

  it('CSRF: a write without the library header is 403 csrf-header-missing', async () => {
    const t = setup();
    const cs = await vase(t);
    t.api.sendsCsrfHeader = false;
    const err = (await t.api.approve(cs.id, 'nora', cs.version).catch((e: unknown) => e)) as ApiError;
    expect([err.status, err.code]).toEqual([403, 'csrf-header-missing']);
  });
});

describe('sandboxReducer', () => {
  it('applies stream events on top of a snapshot and upserts by id', async () => {
    vi.useFakeTimers();
    const t = setup();
    let m = sandboxReducer(initialModel, { type: 'snapshot', state: await t.api.getState() });
    const cs = await vase(t);
    await t.api.approve(cs.id, 'nora');
    for (const e of t.events) m = sandboxReducer(m, { type: 'event', event: e });
    expect(m.data.changesets).toHaveLength(1);
    expect(m.data.changesets[0]!.status).toBe('applied');
    expect(m.data.history.length).toBeGreaterThanOrEqual(4);
    expect(m.data.lastEventId).toBe(t.events.at(-1)!.id);
    vi.useRealTimers();
  });
});
