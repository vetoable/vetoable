import { afterEach, describe, expect, it } from 'vitest';
import type { VetoableChange } from '../src/change/vetoable-change.js';
import { $, ID, mount, text, until, wireChange } from './helpers.js';

// ADR 0026 §5.4-5.5: a trial suggestion is marked on the card in the server's words and applies nothing.
const trial = () =>
  wireChange({ isTrial: true, trialNote: { code: 'trial-no-apply', params: {}, text: 'Trial: nothing will be applied.' } });

afterEach(() => document.body.replaceChildren());

describe('<vetoable-change>: a trial suggestion', () => {
  it('shows a Trial badge and the server words that nothing will be applied', async () => {
    const { el } = await mount<VetoableChange>(`<vetoable-change change-id="${ID}"></vetoable-change>`, [trial()]);
    await until(() => $(el, '[part=trial-note]'));
    expect(text($(el, '[part=trial-note]')!)).toContain('Trial');
    expect(text($(el, '[part=trial-note]')!)).toContain('nothing will be applied');
  });

  it('shows nothing of the kind on an ordinary one', async () => {
    const { el } = await mount<VetoableChange>(`<vetoable-change change-id="${ID}"></vetoable-change>`, [wireChange()]);
    await until(() => $(el, '[part=title]'));
    expect($(el, '[part=trial-note]')).toBeNull();
  });
});
