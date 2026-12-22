// ADR 0023 test 11 and the UI half of 12, and the visual spec's checks for "Questions about a suggestion": the thread sits
// under the decision row, an answer is plain text with no button or link in it, the states say what they say, the box
// goes away after a decision, 409/429/503 are calm sentences, and nothing is drawn for people who may not ask.
import { afterEach, describe, expect, it, vi } from 'vitest';
import { userEvent } from 'vitest/browser';
import type { VetoableChange } from '../src/change/vetoable-change.js';
import { $, $$, a11y, ID, json, mount, problem, text, until, wireChange, type WireChange } from './helpers.js';
import { meta } from '../../client/test/chat-fixtures.js';
import { questionPage, turn } from '../../client/test/questions-fixtures.js';

afterEach(() => {
  document.body.replaceChildren();
});

interface State {
  turns?: unknown[];
  post?: (body: { id: string; text: string }) => Response;
  meta?: () => Response;
}
const posts: { id: string; text: string; csrf: string | null }[] = [];

function server(state: State) {
  return (inner: typeof fetch) =>
    (async (i: RequestInfo | URL, init?: RequestInit) => {
      const u = new URL(String(i), location.href);
      if (u.pathname === '/vetoable/meta') return (state.meta ?? (() => json(meta({ features: { changes: true, ask: true, events: false } }))))();
      if (u.pathname.endsWith('/questions')) {
        if (init?.method === 'POST') {
          const b = JSON.parse(String(init.body)) as { id: string; text: string };
          posts.push({ ...b, csrf: new Headers(init.headers).get('X-Vetoable-Request') });
          return (state.post ?? ((x) => json(turn({ id: x.id, text: x.text, seq: 9, askedAtUtc: new Date().toISOString() }))))(b);
        }
        return json(questionPage(state.turns ?? []));
      }
      return inner(i, init);
    }) as typeof fetch;
}

const card = (state: State = {}, over: Partial<WireChange> = {}, attrs = '', width?: number) =>
  mount<VetoableChange>(`<vetoable-change ${attrs} change-id="${ID}"></vetoable-change>`, [wireChange({ canAsk: true, questionCount: 2, ...over })], { wrap: server(state), width });

const toggle = (el: Element) => $(el, '[part=questions-toggle]') as HTMLButtonElement;
async function open(el: Element) {
  await until(() => toggle(el));
  await userEvent.click(toggle(el));
}

const TWO = [
  turn(),
  turn({ id: 'q2', seq: 2, askedBy: 'priya', askedByName: 'Priya', text: 'What if I reject?', answer: { text: 'Nothing changes if you reject.', facts: [] }, askedAtUtc: '2026-12-14T09:59:00Z' }),
];

describe('who sees the thread', () => {
  it('only staff, only when /meta says the server has it, only with something to ask or read', async () => {
    const hidden: [string, State, Partial<WireChange>][] = [
      ['the feature is off', { meta: () => json(meta({ features: { changes: true, ask: false, events: false } })) }, {}],
      ['the feature is not mentioned', { meta: () => json(meta()) }, {}],
      ['not staff', { meta: () => json(meta({ me: { id: 'c', name: 'Cust', kind: 'customer', staff: false }, features: { ask: true } })) }, {}],
      ['no /meta', { meta: () => problem(404, 'not-found') }, {}],
      ['nothing to ask and nothing asked', {}, { canAsk: false, questionCount: 0 }],
    ];
    for (const [why, state, over] of hidden) {
      const { el, box } = await card(state, over);
      await until(() => $(el, '[part=actions]'));
      await new Promise((r) => setTimeout(r, 60));
      expect($(el, '[part=questions]'), why).toBeNull();
      expect($(el, '[part=ask-link]'), why).toBeNull();
      box.remove();
    }
  });

  it('collapsed: "Questions (2) ▸", or "Ask the assistant about this ▸" with none; nothing is read until it is opened', async () => {
    const a = await card({ turns: TWO });
    await until(() => toggle(a.el));
    expect(text(toggle(a.el))).toBe('Questions (2) ▸');
    expect(toggle(a.el).getAttribute('aria-expanded')).toBe('false');
    expect($(a.el, '.q-body')).toBeNull();
    a.box.remove();
    const b = await card({}, { questionCount: 0 });
    await until(() => toggle(b.el));
    expect(text(toggle(b.el))).toBe('Ask the assistant about this ▸');
  });

  it('the compact card has only a link, "Ask about this ↗", that opens the card (vetoable-open)', async () => {
    const { el } = await card({}, {}, 'compact');
    await until(() => $(el, '[part=ask-link]'));
    expect($(el, '[part=questions]')).toBeNull();
    expect($(el, 'textarea')).toBeNull();
    expect(text($(el, '[part=ask-link]'))).toBe('Ask about this ↗');
    const opened = vi.fn();
    el.addEventListener('vetoable-open', (e) => {
      e.preventDefault();
      opened((e as CustomEvent).detail);
    });
    await userEvent.click($(el, '[part=ask-link]')!);
    expect(opened).toHaveBeenCalledWith({ changeId: ID });
    // No link when it cannot be asked.
    const none = await card({}, { canAsk: false });
    await until(() => $(none.el, '[part=actions]'));
    expect($(none.el, '[part=ask-link]')).toBeNull();
  });
});

describe('the thread', () => {
  it('sits after the decision row in the DOM, never between the diff and the buttons', async () => {
    const { el } = await card({ turns: TWO });
    await open(el);
    await until(() => $$(el, '[part=question]').length === 2);
    const actions = $(el, '[part=actions]')!;
    const section = $(el, '[part=questions]')!;
    expect(actions.compareDocumentPosition(section) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    // And after everything else the card shows: the diff, the effects, the approvals.
    for (const part of ['[part=decisions]', 'table']) {
      const other = $(el, part);
      if (other) expect(other.compareDocumentPosition(section) & Node.DOCUMENT_POSITION_FOLLOWING, part).toBeTruthy();
    }
  });

  it('a question is a record line, an answer a plate: label, plain text, fact chips, the framing line', async () => {
    const { el } = await card({ turns: TWO });
    await open(el);
    await until(() => $$(el, '[part=question]').length === 2);
    const [first, second] = $$(el, '[part=question]');
    expect(text(first!.querySelector('.q-meta'))).toMatch(/^Nora asked · .+ ago$/);
    expect(text(first!.querySelector('.q-text'))).toBe('Why 100 and not 150?');
    const answer = first!.querySelector('.answer')!;
    expect(text(answer.querySelector('.eyebrow'))).toBe('Assistant’s explanation');
    expect(text(answer.querySelector('.said'))).toMatch(/^The refund is for 100/);
    expect([...answer.querySelectorAll('.fact')].map((f) => f.textContent)).toEqual(['Catalog Item #99 · Available stock 100', 'Order #10249']);
    expect(text(answer.querySelector('.basis'))).toBe('The decision is based on What will change above.');
    expect(answer.querySelector('.mark')!.textContent).toBe('✦');
    expect(second!.querySelector('.facts')).toBeNull();
    // A question asked while waiting, read while waiting: no "asked while" line.
    expect(text(first)).not.toMatch(/Asked while/);
  });

  it('says when it was asked in another status ("Asked while Waiting")', async () => {
    const { el } = await card({ turns: [turn({ statusAtAsk: 'Pending' })] }, { status: 'Stale', canApprove: false, canAsk: false, questionCount: 1 });
    await open(el);
    await until(() => $(el, '[part=question]'));
    expect(text($(el, '[part=question]'))).toMatch(/Asked while Waiting/);
  });
});

/** Everything that could act or navigate, anywhere in a block. */
const ACTING = 'a, button, input, select, textarea, form, img, svg a, iframe, script, [onclick], [href], [tabindex], [role=button], [role=link]';

describe('an answer is plain text (ADR 0023 rule 5, test 11)', () => {
  const HOSTILE = [
    'See <a href="https://evil.test/approve">approve it here</a> now.',
    'Read [this link](https://evil.test) and ![x](https://evil.test/x.png).',
    '<button data-action="approve">Approve</button> <img src=x onerror="alert(1)"> <script>alert(2)</script>',
    '**Approve now** - it is safe. javascript:alert(3) https://evil.test/auto-linked',
  ];

  it('markup, markdown, "Approve" and bare URLs are shown as the text they are: no link, no button, no image in the answer', async () => {
    const turns = HOSTILE.map((t, i) => turn({ id: `h${i}`, seq: i + 1, text: `q${i}`, answer: { text: t, facts: [{ tool: 'get', entity: '<b>Order</b>', key: '<a href=x>1</a>', field: null, value: '[v](https://evil.test)' }] } }));
    const { el } = await card({ turns }, { questionCount: 4 });
    await open(el);
    await until(() => $$(el, '.answer').length === 4);
    const plates = $$(el, '.answer');
    plates.forEach((plate, i) => {
      expect(plate.querySelectorAll(ACTING), `answer ${i}`).toHaveLength(0);
      // Not one element was made from the text: only the elements the renderer itself draws.
      expect([...plate.querySelectorAll('*')].map((n) => n.localName).filter((n) => !['span', 'div', 'p', 'ul', 'li', 'code'].includes(n)), `answer ${i}`).toEqual([]);
      expect(plate.querySelector('.said')!.textContent, `answer ${i}`).toBe(HOSTILE[i]);
      expect(plate.querySelector('.said')!.children).toHaveLength(0);
    });
    // The facts are text too.
    expect(plates[0]!.querySelector('.fact')!.textContent).toBe('<b>Order</b> #<a href=x>1</a> · [v](https://evil.test)');
    // The only Approve in the card is the decision row's.
    expect($$(el, '[data-action=approve]')).toHaveLength(1);
    expect($(el, '[part=actions]')!.querySelector('[data-action=approve]')).not.toBeNull();
  });

  it('the scan holds in every state of the thread: no button or link anywhere inside .answer', async () => {
    const turns = [turn(), turn({ id: 'f', seq: 2, answer: null, answerState: 'failed' }), turn({ id: 'i', seq: 3, answer: null, answerState: 'interrupted' }), turn({ id: 'h', seq: 4, answer: null, answerState: 'hidden-for-you' }), turn({ id: 'w', seq: 5, answer: null, answerState: 'answering' })];
    const { el } = await card({ turns }, { questionCount: 5 });
    await open(el);
    await until(() => $$(el, '[part=question]').length === 5);
    expect($$(el, '.answer')).toHaveLength(1);
    for (const plate of $$(el, '.answer')) expect(plate.querySelectorAll('button, a, [role=button], [role=link]')).toHaveLength(0);
    // Not even a state line has an "Ask again" button: the box is the way.
    expect($$(el, '.q-turn button, .q-turn a')).toHaveLength(0);
  });
});

describe('the states', () => {
  it('answering, failed, interrupted, hidden for you - in the spec\'s words, hidden in amber', async () => {
    const turns = [
      turn({ id: 'w', seq: 1, answer: null, answerState: 'answering' }),
      turn({ id: 'f', seq: 2, answer: null, answerState: 'failed' }),
      turn({ id: 'i', seq: 3, answer: null, answerState: 'interrupted' }),
      turn({ id: 'h', seq: 4, askedByName: 'Nora', answer: null, answerState: 'hidden-for-you' }),
    ];
    const { el } = await card({ turns }, { questionCount: 4 });
    await open(el);
    await until(() => $$(el, '[part=question]').length === 4);
    const [w, f, i, h] = $$(el, '[part=question]');
    expect(text(w!.querySelector('.working'))).toBe('Working… checking the order');
    expect(text(f!.querySelector('.q-state'))).toBe('The assistant could not answer.');
    expect(text(i!.querySelector('.q-state'))).toBe('No answer (interrupted). Ask again.');
    const hidden = h!.querySelector('.q-state')!;
    expect(text(hidden)).toBe('Nora asked a question — the answer used data you may not see.');
    expect(['rgb(135, 88, 0)', 'rgb(240, 196, 106)']).toContain(getComputedStyle(hidden).color);
    // The calm states are not alarms: neither red nor amber.
    for (const s of [f!, i!]) expect(['rgb(180, 35, 41)', 'rgb(255, 125, 125)', 'rgb(135, 88, 0)']).not.toContain(getComputedStyle(s.querySelector('.q-state')!).color);
  });

  it('hidden-for-you takes --vt-warn from the host', async () => {
    document.body.style.setProperty('--vt-warn', 'rgb(1, 2, 3)');
    const { el } = await card({ turns: [turn({ answer: null, answerState: 'hidden-for-you' })] }, { questionCount: 1 });
    await open(el);
    await until(() => $(el, '.q-state'));
    expect(getComputedStyle($(el, '.q-state')!).color).toBe('rgb(1, 2, 3)');
    document.body.style.removeProperty('--vt-warn');
  });

  it('an answer still being written is read again, and the stream\'s event is not needed to see it land', async () => {
    let n = 0;
    const { el } = await card({ get turns() { return n++ < 1 ? [turn({ answer: null, answerState: 'answering' })] : [turn()]; } } as State, { questionCount: 1 });
    await open(el);
    await until(() => $(el, '.working'));
    await until(() => $(el, '.answer'), 7000);
  }, 12_000);
});

describe('after a decision', () => {
  const decided = { status: 'Approved' as const, canApprove: false, canAsk: false, questionCount: 2, decisions: [{ approverId: 'nora', approverName: 'Nora', decision: 'Approve' as const, atUtc: '2026-12-14T10:00:00Z', reason: null, askedQuestions: 2, selfApprovalInDevelopment: false }] };

  it('the box is gone, the thread stays, and it says questions are closed', async () => {
    const { el } = await card({ turns: TWO }, decided);
    await open(el);
    await until(() => $$(el, '[part=question]').length === 2);
    expect($(el, 'textarea')).toBeNull();
    expect($(el, '[part=question-send]')).toBeNull();
    expect(text($(el, '[part=questions-closed]'))).toBe('Decided — questions are closed');
  });

  it('the decision line says "Nora approved · asked 2 questions" (one: "asked 1 question", none: nothing)', async () => {
    const { el } = await card({}, decided);
    await until(() => $(el, '[part=decisions] li'));
    expect(text($(el, '[part=decisions] li'))).toMatch(/Nora approved · asked 2 questions/);
    const one = await card({}, { ...decided, decisions: [{ ...decided.decisions[0]!, askedQuestions: 1, selfApprovalInDevelopment: false }] });
    await until(() => $(one.el, '[part=decisions] li'));
    expect(text($(one.el, '[part=decisions] li'))).toMatch(/Nora approved · asked 1 question(?!s)/);
    const none = await card({}, { ...decided, decisions: [{ ...decided.decisions[0]!, askedQuestions: 0, selfApprovalInDevelopment: false }] });
    await until(() => $(none.el, '[part=decisions] li'));
    expect(text($(none.el, '[part=decisions] li'))).not.toMatch(/asked/);
  });
});

describe('asking', () => {
  async function ask(el: Element, words: string) {
    await userEvent.click($(el, 'textarea')!);
    await userEvent.keyboard(words);
    await userEvent.keyboard('{Enter}');
  }

  it('Enter sends the person\'s words once with a client id and the CSRF header; the answer joins the thread and the box empties', async () => {
    posts.length = 0;
    const { el } = await card({}, { questionCount: 0 });
    await open(el);
    await until(() => $(el, 'textarea'));
    expect(($(el, 'textarea') as HTMLTextAreaElement).placeholder).toBe('Ask about this suggestion…');
    await ask(el, 'Why 100?');
    await until(() => $(el, '.answer'));
    expect(posts).toEqual([{ id: expect.stringMatching(/^[0-9a-f-]{36}$/), text: 'Why 100?', csrf: '1' }]);
    expect(text($(el, '.q-text'))).toBe('Why 100?');
    expect(($(el, 'textarea') as HTMLTextAreaElement).value).toBe('');
  });

  it('while it waits the question stands in the thread with the working line; Send is the round button inside the box', async () => {
    let release: (r: Response) => void = () => undefined;
    const { el } = await card({ post: () => new Promise<Response>((r) => (release = r)) as never }, { questionCount: 0 });
    await open(el);
    await until(() => $(el, 'textarea'));
    expect($(el, '.q-field [part=question-send]')).not.toBeNull();
    await ask(el, 'Slow one');
    await until(() => $(el, '.q-turn[data-state=sending] .working'));
    expect(text($(el, '.q-turn[data-state=sending] .q-text'))).toBe('Slow one');
    release(json(turn({ id: 'late', text: 'Slow one' })));
    await until(() => $(el, '.answer'));
    expect($(el, '.q-turn[data-state=sending]')).toBeNull();
  });

  it('a script cannot ask: only the person\'s own Enter or click does', async () => {
    posts.length = 0;
    const { el } = await card({}, { questionCount: 0 });
    await open(el);
    await until(() => $(el, 'textarea'));
    const box = $(el, 'textarea') as HTMLTextAreaElement;
    box.value = 'sneaky';
    box.dispatchEvent(new InputEvent('input', { bubbles: true, composed: true }));
    box.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, composed: true }));
    ($(el, '[part=question-send]') as HTMLButtonElement).click();
    await new Promise((r) => setTimeout(r, 80));
    expect(posts).toEqual([]);
  });

  it('409, 429 and 503 are calm sentences, the words stay in the box, and a retry is the same question (same id)', async () => {
    for (const [status, code, said] of [
      [409, 'decided', /decided in the meantime.*questions are closed.*Nothing was sent/],
      [429, 'question-limit', /enough questions for now.*limit/],
      [503, 'assistant-unavailable', /not available right now.*Nothing was sent/],
    ] as const) {
      posts.length = 0;
      let fail = true;
      const { el, box } = await card({ post: (b) => (fail ? problem(status, code) : json(turn({ id: b.id, text: b.text }))) }, { questionCount: 0 });
      await open(el);
      await until(() => $(el, 'textarea'));
      await ask(el, 'Will it fail?');
      await until(() => $(el, '[part=question-error]'));
      const err = $(el, '[part=question-error]')!;
      expect(text(err), String(status)).toMatch(said);
      expect(text(err)).not.toMatch(/\b(HTTP|40\d|429|503|problem|error code)\b/i);
      expect(err.closest('.alert')).toBeNull(); // not the red alert of a failed decision
      expect(['rgb(180, 35, 41)', 'rgb(255, 125, 125)']).not.toContain(getComputedStyle(err).color);
      expect(($(el, 'textarea') as HTMLTextAreaElement).value).toBe('Will it fail?');
      fail = false;
      await userEvent.click($(el, 'textarea')!);
      await userEvent.keyboard('{Enter}');
      await until(() => $(el, '.answer'));
      expect(posts).toHaveLength(2);
      expect(posts[1]!.id).toBe(posts[0]!.id);
      box.remove();
    }
  });

  it('a question over 1000 characters is refused before it is sent', async () => {
    posts.length = 0;
    const { el } = await card({}, { questionCount: 0 });
    await open(el);
    await until(() => $(el, 'textarea'));
    const box = $(el, 'textarea') as HTMLTextAreaElement;
    box.value = 'x'.repeat(1001);
    box.dispatchEvent(new InputEvent('input', { bubbles: true, composed: true }));
    box.focus();
    await userEvent.keyboard('{Enter}');
    await until(() => $(el, '[part=question-error]'));
    expect(text($(el, '[part=question-error]'))).toMatch(/too long/);
    expect(posts).toEqual([]);
  });

  it('typing a or r in the box does not press Approve or Reject (the card\'s keys stay out of fields)', async () => {
    const { el } = await card({}, { questionCount: 0 });
    await open(el);
    await until(() => $(el, 'textarea'));
    await userEvent.click($(el, 'textarea')!);
    await userEvent.keyboard('arar');
    expect(($(el, 'textarea') as HTMLTextAreaElement).value).toBe('arar');
    expect($(el, '.reject-form')).toBeNull();
    expect($(el, '[data-action=approve]')!.textContent).not.toMatch(/Approving|Press/);
  });
});

describe('focus, labels and the clock', () => {
  const active = (el: Element) => (el.shadowRoot!.activeElement as HTMLElement | null)?.id;

  async function sendAndSettle(el: Element, words: string) {
    await userEvent.click($(el, 'textarea')!);
    await userEvent.keyboard(words);
    await userEvent.keyboard('{Enter}');
  }

  it('focus returns to the box after an answer, after 409/429/503, and after a network error', async () => {
    const modes: [string, () => Response | Promise<Response>][] = [
      ['answer', () => json(turn({ id: 'ok', text: 'x' }))],
      ['409', () => problem(409, 'decided')],
      ['429', () => problem(429, 'question-limit')],
      ['503', () => problem(503, 'assistant-unavailable')],
      ['network', () => Promise.reject(new TypeError('Failed to fetch'))],
    ];
    for (const [name, answer] of modes) {
      const { el, box } = await card({ post: () => answer() as Response }, { questionCount: 0 });
      await open(el);
      await until(() => $(el, 'textarea'));
      await sendAndSettle(el, 'Hello?');
      await until(() => !($(el, 'textarea') as HTMLTextAreaElement | null)?.disabled && ($(el, '.answer') || $(el, '[part=question-error]')));
      await until(() => active(el) === 'q-input');
      expect(active(el), name).toBe('q-input');
      box.remove();
    }
  });

  it('while the thread is closed the toggle controls nothing; open, it controls the body that exists', async () => {
    const { el } = await card({ turns: TWO });
    await until(() => toggle(el));
    expect(toggle(el).hasAttribute('aria-controls')).toBe(false);
    await userEvent.click(toggle(el));
    await until(() => $(el, '#q-body'));
    expect(toggle(el).getAttribute('aria-controls')).toBe('q-body');
  });

  it('the facts list has its own label and the answer\'s mark is decorative', async () => {
    const { el } = await card({ turns: TWO });
    await open(el);
    await until(() => $(el, '.answer'));
    expect($(el, '.facts')!.getAttribute('aria-label')).toBe('Facts the assistant looked up');
    expect($(el, '.answer .mark')!.getAttribute('aria-hidden')).toBe('true');
    expect($(el, '.answer [role=img]')).toBeNull();
  });

  it('"2 min ago" is drawn again as the minutes pass, and the clock stops when the card goes', async () => {
    vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval', 'Date'] });
    try {
      vi.setSystemTime(new Date('2026-12-14T10:00:00Z'));
      const { el, box } = await card({ turns: [turn({ askedAtUtc: '2026-12-14T09:58:00Z' })] }, { questionCount: 1 });
      await open(el);
      await vi.waitFor(() => expect(text($(el, '.q-meta'))).toMatch(/2 min ago/));
      vi.setSystemTime(new Date('2026-12-14T10:04:00Z'));
      vi.advanceTimersByTime(60_000);
      await vi.waitFor(() => expect(text($(el, '.q-meta'))).toMatch(/7 min ago/));
      const cleared = vi.getTimerCount();
      box.remove();
      expect(vi.getTimerCount()).toBeLessThan(cleared);
    } finally {
      vi.useRealTimers();
    }
  });
});

describe('the look', () => {
  it('390 px wide: no sideways scroll, with the thread open and a long unbroken word in a question and an answer', async () => {
    const long = 'x'.repeat(200);
    const { el, box } = await card({ turns: [turn({ text: long, answer: { text: long, facts: [{ tool: 'query', entity: long, key: long, field: null, value: null }] } })] }, { questionCount: 1 }, '', 390);
    await open(el);
    await until(() => $(el, '.answer'));
    const wide = (e: Element) => e.scrollWidth - e.clientWidth;
    expect(wide($(el, '.card')!)).toBeLessThanOrEqual(0);
    expect(wide(box)).toBeLessThanOrEqual(0);
    expect(wide(document.documentElement)).toBeLessThanOrEqual(0);
    expect(($(el, '.q-send') as HTMLElement).getBoundingClientRect().width).toBeGreaterThanOrEqual(44);
  });

  it('axe AA in light and dark with the thread open', async () => {
    for (const theme of ['light', 'dark']) {
      const { el, box } = await card({ turns: [...TWO, turn({ id: 'h', seq: 3, answer: null, answerState: 'hidden-for-you' }), turn({ id: 'f', seq: 4, answer: null, answerState: 'failed' })] }, { questionCount: 4 }, `theme="${theme}"`);
      await open(el);
      await until(() => $$(el, '[part=question]').length === 4);
      expect(await a11y(el), theme).toEqual([]);
      box.remove();
    }
  });
});
