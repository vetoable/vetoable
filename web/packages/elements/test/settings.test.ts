// <vetoable-settings> (ADR 0030 step 1): "Needs attention" on top, the groups that fold, a filter box, a quiet
// "protects approvals" label, nothing to edit - and the console section only for the people the server says may view settings.
// The last describe is the page end to end in Chromium against the mock server: the console, its route, the filter, a group opened.
import { afterEach, describe, expect, it } from 'vitest';
import { userEvent } from 'vitest/browser';
import type { VetoableSettings } from '../src/settings/vetoable-settings.js';
import { filterGroup, settingMatches } from '../src/settings/vetoable-settings.js';
import type { VetoableConsole } from '../src/console/vetoable-console.js';
import { sectionsFor } from '../src/console/vetoable-console.js';
import { normalizeSettings } from '@vetoable/client';
import { $, $$, a11y, deepText, json, mount, problem, text, until, wireChange } from './helpers.js';
import { meta } from '../../client/test/chat-fixtures.js';
import { settings, settingsGroup, settingsItem } from '../../client/test/settings-fixtures.js';

const asked: { url: URL; method: string }[] = [];

afterEach(() => {
  document.body.replaceChildren();
  history.replaceState(null, '', location.pathname + location.search);
  asked.length = 0;
});

const VIEWER = meta({ features: { changes: true, settings: true }, can: { viewSettings: true } });
const server = (answer: (u: URL) => Response, m: unknown = VIEWER) =>
  (inner: typeof fetch) =>
    (async (i: RequestInfo | URL, init?: RequestInit) => {
      const u = new URL(String(i), location.href);
      if (u.pathname === '/vetoable/meta') return json(m);
      if (u.pathname === '/vetoable/settings') {
        asked.push({ url: u, method: init?.method ?? 'GET' });
        return answer(u);
      }
      return inner(i, init);
    }) as typeof fetch;

const open = (answer: (u: URL) => Response = () => json(settings()), attrs = '', width?: number) =>
  mount<VetoableSettings>(`<vetoable-settings ${attrs}></vetoable-settings>`, [], { wrap: server(answer), width });

const groupOf = (el: Element, id: string) => $(el, `details[data-group="${id}"]`) as HTMLDetailsElement;
const itemOf = (el: Element, id: string) => $(el, `[part=item][data-id="${id}"]`)!;
const shownGroups = (el: Element) => $$(el, 'details[part=group]').map((d) => d.getAttribute('data-group'));
/** Every group starts folded: a person opens the ones they read. */
const openAll = async (el: Element) => {
  await until(() => $$(el, 'details[part=group]').length > 0);
  for (const d of $$(el, 'details[part=group]') as HTMLDetailsElement[]) if (!d.open) await userEvent.click(d.querySelector('summary')!);
  await until(() => ($$(el, 'details[part=group]') as HTMLDetailsElement[]).every((d) => d.open));
};
const type = async (el: Element, words: string) => {
  const box = $(el, 'input[type=search]') as HTMLInputElement;
  await userEvent.fill(box, words);
};

describe('<vetoable-settings>', () => {
  it('"Needs attention" comes first, then the filter and every group in the server\'s order', async () => {
    const { el } = await open();
    await until(() => $(el, '[part=attention-item]'));
    expect(text($(el, '[role=heading]'))).toBe('Settings');
    expect(asked.map((a) => [a.method, a.url.pathname + a.url.search])).toEqual([['GET', '/vetoable/settings']]);
    const order = [...$(el, '.settings')!.children].map((c) => c.getAttribute('part') ?? c.localName);
    expect(order.slice(0, 4)).toEqual(['header', 'attention', 'find', 'group']);
    expect($$(el, '[part=attention-item]').map((a) => [a.getAttribute('data-kind'), text(a.querySelector('.kind'))])).toEqual([['warning', 'Warning'], ['advice', 'Advice'], ['note', 'Note']]);
    expect(text($(el, '[part=attention]'))).toContain('Staff endpoints accept any signed-in user.');
    expect($(el, '[part=attention]')!.classList.contains('has-warning')).toBe(true);
    expect(shownGroups(el)).toEqual(['approvals', 'visibility', 'agents', 'cards', 'guards', 'background', 'console', 'versions']);
    expect($$(el, '.group-title').map(text)).toEqual(['Who approves', 'Who can see what', 'Agents', 'Data shown on cards', 'Guards', 'Background work', 'Console and API', 'Versions']);
    expect(text(groupOf(el, 'approvals').querySelector('.group-count'))).toBe('7 settings');
    expect(text(groupOf(el, 'agents').querySelector('.group-count'))).toBe('1 setting');
    expect(await a11y(el)).toEqual([]); // folded
    await openAll(el);
    expect(await a11y(el)).toEqual([]); // and with every group open
  });

  it('a setting shows its label, its value, where it comes from and, quietly, that it protects approvals', async () => {
    const { el } = await open();
    await until(() => $(el, '[part=item]'));
    const approvers = itemOf(el, 'approvals.approvers');
    expect(text(approvers.querySelector('dt'))).toBe('Who may approve');
    expect(text(approvers.querySelector('[part=value]'))).toBe('The people on the list Vetoable:Approvers');
    expect([...approvers.querySelectorAll('[part=values] li')].map(text)).toEqual(['marcus', 'nora']);
    expect(text(approvers.querySelector('[part=source]'))).toBe('From the app’s configuration');
    expect(text(approvers.querySelector('[part=protects]'))).toBe('protects approvals');
    // One that protects nothing: no label.
    expect(itemOf(el, 'approvals.autoApply').querySelector('[part=protects]')).toBeNull();
    expect(text(itemOf(el, 'approvals.autoApply').querySelector('[part=source]'))).toBe('From Vetoable’s default');
    // Every source in words.
    expect(text(itemOf(el, 'action:refunds.issue.approvals').querySelector('[part=source]'))).toBe('From an attribute in the app’s code');
    expect(text(itemOf(el, 'visibility.staff').querySelector('[part=source]'))).toBe('From the app’s policy');
    expect(text(itemOf(el, 'cards.currency').querySelector('[part=source]'))).toBe('From the app’s code');
    expect(text(itemOf(el, 'guards.httpRead.json').querySelector('[part=source]'))).toBe('From vetoable.json');
    expect(text(itemOf(el, 'versions.schema').querySelector('[part=source]'))).toBe('From fixed in this version');
    // The page says once where such settings are set.
    expect(text($(el, '[part=protects-about]'))).toBe('Settings marked “protects approvals” decide who may approve, apply or see something. They are set in the app’s code or configuration, not on this page.');
    // A section per action, under its group.
    expect([...groupOf(el, 'approvals').querySelectorAll('.section-title')].map(text)).toEqual(['Refund', 'Place an order on hold']);
  });

  it('a long list is cut: "and 5 more"', async () => {
    const { el } = await open();
    await until(() => $(el, '[part=item]'));
    const readers = itemOf(el, 'visibility.sensitiveReaders');
    expect(readers.querySelectorAll('[part=values] li:not(.more)').length).toBe(20);
    expect(text(readers.querySelector('[part=more]'))).toBe('and 5 more');
  });

  it('there is nothing to edit: no button, no field but the filter, no link', async () => {
    const { el } = await open();
    await until(() => $(el, '[part=item]'));
    expect($$(el, 'button, select, textarea, a, [contenteditable]')).toEqual([]);
    expect($$(el, 'input').map((i) => i.getAttribute('type'))).toEqual(['search']);
    expect(asked.every((a) => a.method === 'GET')).toBe(true);
  });

  it('every group starts folded, "Needs attention" is open; a group opens, stays open and folds again', async () => {
    const { el } = await open();
    await until(() => $(el, '[part=attention-item]'));
    expect(($$(el, 'details[part=group]') as HTMLDetailsElement[]).map((d) => d.open)).toEqual(Array(8).fill(false));
    expect($(el, '[part=attention]')!.localName).toBe('section'); // not something that folds
    expect($(el, '[part=attention-item]')!.getBoundingClientRect().height).toBeGreaterThan(0);
    expect(itemOf(el, 'approvals.approvers').checkVisibility()).toBe(false); // folded: not shown
    const approvals = groupOf(el, 'approvals');
    await userEvent.click(approvals.querySelector('summary')!);
    await until(() => groupOf(el, 'approvals').open);
    expect(itemOf(el, 'approvals.approvers').checkVisibility()).toBe(true);
    expect(groupOf(el, 'visibility').open).toBe(false); // the others are as they were
    (el as VetoableSettings).requestUpdate();
    await (el as VetoableSettings).updateComplete;
    expect(groupOf(el, 'approvals').open).toBe(true);
    // The keyboard folds it again (a summary is a button to the browser).
    approvals.querySelector('summary')!.focus();
    await userEvent.keyboard('{Enter}');
    await until(() => !groupOf(el, 'approvals').open);
  });

  it('the filter box leaves the settings that hold every word, opens their groups and says how many', async () => {
    const { el } = await open();
    await until(() => $(el, '[part=item]'));
    await userEvent.click(groupOf(el, 'guards').querySelector('summary')!); // opened by the person
    await until(() => groupOf(el, 'guards').open);
    await type(el, 'refund approvals');
    await until(() => shownGroups(el).length === 1);
    expect(shownGroups(el)).toEqual(['approvals']);
    expect(groupOf(el, 'approvals').open).toBe(true); // looking for it: shown, though nobody opened it
    expect($$(el, '[part=item]').map((i) => i.getAttribute('data-id'))).toEqual(['action:refunds.issue.approvals']); // by its section's title and its own label
    expect(text($(el, '[part=count]'))).toBe('1 setting matches');
    await type(el, 'POLICY');
    await until(() => text($(el, '[part=count]')) === '1 setting matches' && shownGroups(el)[0] === 'visibility');
    await type(el, 'marcus'); // a name on a list is found too
    await until(() => $$(el, '[part=item]').length === 1 && itemOf(el, 'approvals.approvers'));
    await type(el, 'zebra');
    await until(() => text($(el, '[part=count]')) === 'No setting matches “zebra”.');
    expect($$(el, '[part=item]')).toEqual([]);
    expect($(el, '[part=attention]')).not.toBeNull(); // what needs attention is not filtered away
    await type(el, '');
    await until(() => shownGroups(el).length === 8);
    expect(text($(el, '[part=count]'))).toBe('');
    expect(groupOf(el, 'approvals').open).toBe(false); // the filter is gone: folded as before
    expect(groupOf(el, 'guards').open).toBe(true); // and what the person opened stays open
    expect(await a11y(el)).toEqual([]);
  });

  it('the filter as a function: every word, in the label, the value, a list entry or the title above', () => {
    const view = normalizeSettings(settings());
    const item = view.groups[0]!.items[0]!;
    expect(settingMatches(item, [])).toBe(true);
    expect(settingMatches(item, ['approve', 'nora'])).toBe(true);
    expect(settingMatches(item, ['approve', 'zebra'])).toBe(false);
    expect(settingMatches(item, ['who approves'], 'Who approves')).toBe(true);
    expect(filterGroup(view.groups[0]!, '   ')).toBe(view.groups[0]);
    expect(filterGroup(view.groups[0]!, 'nothing-like-this')).toBeNull();
    expect(filterGroup(view.groups[0]!, 'hold')!.sections.map((s) => s.id)).toEqual(['action:orders.hold']);
  });

  it('nothing found at startup: said in one line, without the warning colour', async () => {
    const { el } = await open(() => json(settings({ attention: [], degraded: false })));
    await until(() => $(el, '[part=attention]'));
    expect(text($(el, '[part=attention-none]'))).toBe('Nothing needs attention.');
    expect($(el, '[part=attention]')!.classList.contains('has-warning')).toBe(false);
    expect($$(el, '[part=attention-item]')).toEqual([]);
  });

  it('a source or a group a later server adds is shown as sent, not dropped', async () => {
    const later = settingsGroup({ id: 'later', title: 'Something new', about: '', items: [settingsItem({ id: 'later.x', label: 'A later setting', value: 'On', source: 'database', protects: false })], sections: [] });
    const { el } = await open(() => json(settings({ groups: [later] })));
    await until(() => $(el, '[part=item]'));
    expect(text(itemOf(el, 'later.x').querySelector('[part=source]'))).toBe('From database');
    expect(groupOf(el, 'later').querySelector('.about')).toBeNull();
  });

  it('a person who may not view settings reads "only for staff", never a status code, and no setting', async () => {
    const { el } = await open(() => problem(403, 'forbidden'));
    await until(() => $(el, '.alert'));
    expect(text($(el, '.alert'))).toBe('This is only available to staff.');
    expect($$(el, '[part=item], [part=attention], input')).toEqual([]);
  });

  it('says suggestion and approve - no words from version control', async () => {
    const { el } = await open();
    await until(() => $(el, '[part=item]'));
    await openAll(el);
    expect(text($(el, '.settings'))).not.toMatch(/\b(change ?sets?|revert|commit|merge|branch|pull request|diff)\b/i);
  });

  it('on a phone a label sits above its value and nothing runs off the side; dark is readable', async () => {
    const { el, box } = await open(() => json(settings()), 'theme="dark"', 360);
    await until(() => $(el, '[part=item]'));
    await openAll(el);
    const item = itemOf(el, 'approvals.approvers');
    const dt = item.querySelector('dt')!.getBoundingClientRect();
    const dd = item.querySelector('dd')!.getBoundingClientRect();
    expect(dd.top).toBeGreaterThanOrEqual(dt.bottom - 1); // stacked, not side by side
    expect($(el, '.settings')!.scrollWidth).toBeLessThanOrEqual(box.clientWidth + 1);
    for (const part of $$(el, 'summary, input')) expect(part.getBoundingClientRect().height).toBeGreaterThanOrEqual(44); // a finger's size
    expect(getComputedStyle($(el, '.settings')!).colorScheme).toBe('dark');
    expect(await a11y(el)).toEqual([]); // contrast included

    const wide = await open(() => json(settings()), '', 900);
    await until(() => $(wide.el, '[part=item]'));
    await openAll(wide.el);
    const row = itemOf(wide.el, 'approvals.approvers');
    expect(row.querySelector('dd')!.getBoundingClientRect().left).toBeGreaterThan(row.querySelector('dt')!.getBoundingClientRect().right - 1); // side by side
  });
});

describe('the console section', () => {
  const ALL = { changes: true, records: true, audit: true, agentRuns: true, agents: true, chat: true, reviewRecord: true, settings: true, events: false };
  const can = (c: Record<string, boolean>) => meta({ features: ALL, can: { readAudit: false, viewAgentRuns: false, administer: false, viewReviewRecord: false, viewSettings: false, ...c } });

  it('is listed only with the right and the feature, last under Admin', () => {
    expect(sectionsFor(can({ viewSettings: true }) as never, false)).toEqual(['inbox', 'assistant', 'history', 'admin-settings']);
    expect(sectionsFor(can({}) as never, false)).toEqual(['inbox', 'assistant', 'history']);
    expect(sectionsFor(can({ administer: true }) as never, false)).toEqual(['inbox', 'assistant', 'history', 'admin-agents']); // the server says who may view; the page does not guess from another right
    expect(sectionsFor(meta({ features: { ...ALL, settings: false }, can: { viewSettings: true } }) as never, false)).toEqual(['inbox', 'assistant', 'history']);
    const older = meta({ features: { changes: true }, can: { readAudit: false, viewAgentRuns: false, administer: false, viewReviewRecord: false } }); // a server before ADR 0030
    expect(sectionsFor(older as never, false)).toEqual(['inbox', 'history']);
    expect(sectionsFor(can({ readAudit: true, viewSettings: true }) as never, true)).toEqual(['inbox', 'history', 'admin-log', 'admin-settings']); // a viewer for auditors reads it too
  });
});

describe('the settings page, end to end in the console (Chromium, the mock server)', () => {
  const ADMIN = meta({
    me: { id: 'nora', name: 'Nora Lind', kind: 'person', staff: true },
    features: { changes: true, settings: true, events: false },
    can: { readAudit: false, viewAgentRuns: false, administer: false, viewReviewRecord: false, viewSettings: true, rights: {} },
  });
  const STAFF = meta({ features: { changes: true, settings: true, events: false } });

  it('Nora opens Settings from the menu, reads what needs attention, finds a setting and opens a group', async () => {
    const { el } = await mount<VetoableConsole>('<vetoable-console></vetoable-console>', [wireChange()], { wrap: server(() => json(settings()), ADMIN) });
    await until(() => $$(el, 'nav a').length === 3);
    expect($$(el, 'nav a').map(text)).toEqual(['Inbox', 'History', 'Settings']);
    expect(text($(el, '[part=admin]'))).toBe('Admin');
    expect(asked).toEqual([]); // not read before she opens it
    const link = $$(el, 'nav a').find((a) => text(a) === 'Settings')!;
    expect(link.getAttribute('href')).toBe('#/admin/settings');
    await userEvent.click(link);
    await until(() => $(el, 'main vetoable-settings'));
    expect(location.hash).toBe('#/admin/settings');
    expect($(el, 'nav a[aria-current=page]')!.getAttribute('href')).toBe('#/admin/settings');
    expect($(el, 'main')!.getAttribute('aria-label')).toBe('Settings');
    const page = $(el, 'main vetoable-settings') as VetoableSettings;
    await until(() => page.shadowRoot?.querySelector('[part=item]'));
    const root = page.shadowRoot!;
    // What needs attention is the first thing under the heading.
    expect(deepText(root).indexOf('Needs attention')).toBeLessThan(deepText(root).indexOf('Who approves'));
    expect(text(root.querySelector('[part=attention-item]'))).toContain('Staff endpoints accept any signed-in user.');
    // She looks for who approves refunds.
    await userEvent.fill(root.querySelector('input[type=search]') as HTMLInputElement, 'refund approvals');
    await until(() => root.querySelectorAll('[part=item]').length === 1);
    expect(text(root.querySelector('[part=item] dt'))).toBe('Approvals needed');
    expect(text(root.querySelector('[part=item] [part=value]'))).toBe('2');
    expect(text(root.querySelector('[part=item] [part=protects]'))).toBe('protects approvals');
    await userEvent.fill(root.querySelector('input[type=search]') as HTMLInputElement, '');
    await until(() => root.querySelectorAll('details[part=group]').length === 8);
    // She opens a group and reads it.
    const guards = root.querySelector('details[data-group=guards]') as HTMLDetailsElement;
    expect(guards.open).toBe(false);
    await userEvent.click(guards.querySelector('summary')!);
    await until(() => guards.open);
    expect(text(guards.querySelector('[part=item] [part=values]'))).toBe('fx.example.com');
    // Nothing was written, and the page was read once.
    expect(asked.map((a) => a.method)).toEqual(['GET']);
    expect(await a11y(el)).toEqual([]);
    // A reload of the address lands on the same page.
    location.hash = '#/inbox';
    await until(() => $(el, 'main vetoable-inbox'));
    location.hash = '#/admin/settings';
    await until(() => $(el, 'main vetoable-settings'));
  });

  it('someone without the right sees no Settings item, and the address shows the Inbox instead', async () => {
    location.hash = '#/admin/settings';
    const { el } = await mount<VetoableConsole>('<vetoable-console></vetoable-console>', [wireChange()], { wrap: server(() => problem(403, 'forbidden'), STAFF) });
    await until(() => $$(el, 'nav a').length === 2);
    expect($$(el, 'nav a').map(text)).toEqual(['Inbox', 'History']);
    expect($(el, '[part=admin]')).toBeNull();
    await until(() => $(el, 'main vetoable-inbox'));
    expect($(el, 'main vetoable-settings')).toBeNull();
    expect(asked).toEqual([]); // the settings were never asked for
  });

  it('on a phone the page fits the console', async () => {
    location.hash = '#/admin/settings';
    const { el, box } = await mount<VetoableConsole>('<vetoable-console></vetoable-console>', [wireChange()], { wrap: server(() => json(settings()), ADMIN), width: 360 });
    await until(() => $(el, 'main vetoable-settings')?.shadowRoot?.querySelector('[part=item]'));
    expect($(el, 'main')!.scrollWidth).toBeLessThanOrEqual(box.clientWidth + 1);
    expect(await a11y(el)).toEqual([]);
  });
});
