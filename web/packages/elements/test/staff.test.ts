// "This is only available to staff." - a 403 on a read means it was never this person's to see, which is not the same as
// a decision overtaken ("You can no longer do that"). Each window once; audit and agents ask /meta before choosing.
import { afterEach, describe, expect, it } from 'vitest';
import { $, ID, json, mount, problem, text, until } from './helpers.js';
import { meta } from '../../client/test/chat-fixtures.js';

const STAFF_ONLY = 'This is only available to staff.';

afterEach(() => {
  document.body.replaceChildren();
});

/** Every read answers 403, and /meta says the person is not staff (or says nothing). */
function refused(opts: { staff?: boolean | null } = {}) {
  return () =>
    (async (i: RequestInfo | URL) => {
      const u = new URL(String(i), location.href);
      if (u.pathname === '/vetoable/meta')
        return opts.staff === null ? problem(404, 'not-found') : json(meta({ me: { id: 'nina', name: 'Nina', kind: 'person', staff: opts.staff ?? false } }));
      return problem(403, 'forbidden');
    }) as typeof fetch;
}

describe('a 403 on a read says "only available to staff", in every window', () => {
  it.each([
    ['vetoable-inbox', '', '.alert'],
    ['vetoable-changes', 'view="all"', '.alert'],
    ['vetoable-change', `change-id="${ID}"`, '.alert'],
    ['vetoable-record-history', 'entity="Order" key="10249"', '.alert'],
    ['vetoable-agent-runs', '', '.alert'],
    ['vetoable-agent-run', 'run-id="chat:sam:1"', '.alert'],
    ['vetoable-audit', '', '.note'],
    ['vetoable-agents', '', '.alert'],
  ])('<%s>', async (tag, attrs, sel) => {
    const { el } = await mount<HTMLElement>(`<${tag} ${attrs}></${tag}>`, [], { wrap: refused() });
    await until(() => text($(el, sel)) === STAFF_ONLY);
    expect(text(el.shadowRoot!.querySelector('main, section, article, div') ?? null)).not.toContain('You can no longer do that');
  });

  it('<vetoable-chat>: /meta says not staff, so the chat says it up front', async () => {
    const { el } = await mount<HTMLElement>('<vetoable-chat></vetoable-chat>', [], { wrap: refused() });
    await until(() => text($(el, '.chat > .failed')) === STAFF_ONLY);
  });

  it('<vetoable-record-badge> stays away quietly, as for a record it may not read', async () => {
    const { el } = await mount<HTMLElement>('<vetoable-record-badge entity="Order" key="10249"></vetoable-record-badge>', [], { wrap: refused() });
    await until(() => el.hasAttribute('empty'));
    expect($(el, '[part=badge]')).toBeNull();
  });

  it('staff who are not auditors still read the auditors’ note; without /meta, the auditors’ note too', async () => {
    const { el } = await mount<HTMLElement>('<vetoable-audit></vetoable-audit>', [], { wrap: refused({ staff: true }) });
    await until(() => $(el, '.note'));
    expect(text($(el, '.note'))).toMatch(/Only auditors can search the whole log/);
    const { el: noMeta } = await mount<HTMLElement>('<vetoable-audit></vetoable-audit>', [], { wrap: refused({ staff: null }) });
    await until(() => $(noMeta, '.note'));
    expect(text($(noMeta, '.note'))).toMatch(/Only auditors/);
  });

  it('a decision refused is still "you can no longer do that" (the other wording stays for decisions)', async () => {
    const { el } = await mount<HTMLElement>(`<vetoable-change change-id="${ID}"></vetoable-change>`, [], {
      wrap: () =>
        (async (i: RequestInfo | URL, init?: RequestInit) =>
          init?.method === 'POST'
            ? problem(403, 'forbidden')
            : new URL(String(i), location.href).pathname === '/vetoable/meta'
              ? problem(404, 'not-found')
              : json((await import('./helpers.js')).wireChange())) as typeof fetch,
    });
    await until(() => $(el, '[data-action=approve]'));
    const { userEvent } = await import('vitest/browser');
    await userEvent.click($(el, '[data-action=approve]')!);
    await until(() => $(el, '.alert'));
    expect(text($(el, '.alert'))).toBe('You can no longer do that. Here is how it stands now.');
  });
});
