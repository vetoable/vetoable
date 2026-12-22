// <vetoable-settings>: every setting in force, in one place (ADR 0030 step 1). "Needs attention" first - what the startup
// checks found, always open - then a filter box and the groups (Who approves, Who can see what, Agents, ...), each folded
// until a person opens it (the filter opens the groups that hold a match). A
// setting shows its value, where it comes from and, quietly, "protects approvals" when it decides who may approve, apply
// or see something. Only for someone /meta says may view settings; the server decides on every read (403 for anyone
// else). It reads GET /vetoable/settings and shows it: there is nothing to edit, and it writes nothing.
import { html, nothing, type PropertyDeclarations } from 'lit';
import type { Settings, SettingsGroup, SettingsItem, SettingsSection } from '@vetoable/client';
import { VetoableElement, define } from '../base.js';
import { theme } from '../theme.js';
import type { MessageKey } from '../messages.js';
import { settingsStyles } from './styles.js';

const SOURCES = ['code', 'attribute', 'vetoable.json', 'appsettings', 'policy', 'default', 'fixed'];

/** Does the setting hold every word of the filter (in its label, value, list or the title it sits under)? */
export function settingMatches(item: SettingsItem, words: readonly string[], under = ''): boolean {
  if (words.length === 0) return true;
  const text = [item.label, item.value, ...(item.values ?? []), under].join(' ').toLowerCase();
  return words.every((w) => text.includes(w));
}

/** The group with only what the filter leaves; null when nothing is left. */
export function filterGroup(group: SettingsGroup, query: string): SettingsGroup | null {
  const words = query.toLowerCase().split(/\s+/).filter((w) => w !== '');
  if (words.length === 0) return group;
  const items = group.items.filter((i) => settingMatches(i, words, group.title));
  const sections = group.sections
    .map((s): SettingsSection => ({ ...s, items: s.items.filter((i) => settingMatches(i, words, `${group.title} ${s.title}`)) }))
    .filter((s) => s.items.length > 0);
  return items.length + sections.length === 0 ? null : { ...group, items, sections };
}

const countOf = (g: SettingsGroup): number => g.items.length + g.sections.reduce((n, s) => n + s.items.length, 0);

export class VetoableSettings extends VetoableElement {
  static override styles = [theme, settingsStyles];

  static override properties: PropertyDeclarations = {
    filter: {},
    view: { state: true },
    opened: { state: true },
    loading: { state: true },
    error: { state: true },
  };

  /** The words in the filter box: only settings that hold all of them are shown. */
  declare filter: string;
  declare protected view: Settings | null;
  /** The groups a person opened, by id: every group starts folded. */
  declare protected opened: ReadonlySet<string>;
  declare protected loading: boolean;
  declare protected error: string | null;

  private generation = 0;

  constructor() {
    super();
    this.filter = '';
    this.view = null;
    this.opened = new Set();
    this.loading = true;
    this.error = null;
  }

  override connectedCallback(): void {
    super.connectedCallback();
    void this.load();
  }

  async load(): Promise<void> {
    const gen = ++this.generation;
    this.loading = true;
    this.error = null;
    try {
      const view = await this.api.getSettings();
      if (gen === this.generation) this.view = view;
    } catch (e) {
      if (gen === this.generation) this.error = this.readErrorText(e);
    } finally {
      if (gen === this.generation) this.loading = false;
    }
  }

  /** The browser opened or folded a group: remember it, so a filter does not undo what the person did. */
  private toggled(id: string, e: Event): void {
    const open = (e.currentTarget as HTMLDetailsElement).open;
    if (open === this.opened.has(id)) return;
    const next = new Set(this.opened);
    if (open) next.add(id);
    else next.delete(id);
    this.opened = next;
  }

  private source(s: string): string {
    return SOURCES.includes(s) ? this.t(`settings.source.${s}` as MessageKey) : s;
  }

  private item(i: SettingsItem): unknown {
    const t = this.t.bind(this);
    return html`<div class="item" part="item" data-id=${i.id}>
      <dt>${i.label}</dt>
      <dd>
        <span class="value" part="value">${i.value}</span>
        ${i.values && i.values.length + i.more > 0
          ? html`<ul class="values" part="values">
              ${i.values.map((v) => html`<li>${v}</li>`)}
              ${i.more > 0 ? html`<li class="more" part="more">${t('settings.more', { n: i.more })}</li>` : nothing}
            </ul>`
          : nothing}
        <span class="meta">
          <span part="source">${t('settings.source')} ${this.source(i.source)}</span>
          ${i.protects ? html`<span class="protects" part="protects">${t('settings.protects')}</span>` : nothing}
        </span>
      </dd>
    </div>`;
  }

  private group(g: SettingsGroup, filtering: boolean): unknown {
    const t = this.t.bind(this);
    const n = countOf(g);
    // While a filter is on, every group that still has a setting is open: the person is looking for it.
    const open = filtering || this.opened.has(g.id);
    return html`<details part="group" data-group=${g.id} ?open=${open} @toggle=${(e: Event) => (filtering ? undefined : this.toggled(g.id, e))}>
      <summary><span class="group-title" role="heading" aria-level=${this.subLevel}>${g.title}</span>
        <span class="group-count">${n === 1 ? t('settings.count.one') : t('settings.count.many', { n })}</span></summary>
      <div class="body">
        ${g.about ? html`<p class="about">${g.about}</p>` : nothing}
        ${g.items.length > 0 ? html`<dl>${g.items.map((i) => this.item(i))}</dl>` : nothing}
        ${g.sections.map(
          (s) => html`<div class="section" part="section" data-section=${s.id}>
            <div class="section-title" role="heading" aria-level=${Math.min(6, this.subLevel + 1)}>${s.title}</div>
            <dl>${s.items.map((i) => this.item(i))}</dl>
          </div>`,
        )}
      </div>
    </details>`;
  }

  private attention(view: Settings): unknown {
    const t = this.t.bind(this);
    const warning = view.attention.some((a) => a.kind === 'warning');
    return html`<section class="attention ${warning ? 'has-warning' : ''}" part="attention" aria-labelledby="attention-title">
      <div class="attention-title" id="attention-title" role="heading" aria-level=${this.subLevel}>${t('settings.attention')}</div>
      ${view.attention.length === 0
        ? html`<p class="quiet" part="attention-none">${t('settings.attention.none')}</p>`
        : html`<ul>
            ${view.attention.map(
              (a) => html`<li part="attention-item" data-kind=${a.kind}><span class="kind" data-kind=${a.kind}>${t(`settings.attention.${a.kind}` as MessageKey)}</span><span>${a.text}</span></li>`,
            )}
          </ul>`}
    </section>`;
  }

  private body(view: Settings): unknown {
    const t = this.t.bind(this);
    const query = this.filter.trim();
    const groups = view.groups.map((g) => filterGroup(g, query)).filter((g): g is SettingsGroup => g !== null);
    const found = groups.reduce((n, g) => n + countOf(g), 0);
    return html`${this.attention(view)}
      <div class="find" part="find">
        <label for="find">${t('settings.filter')}</label>
        <input id="find" type="search" autocomplete="off" spellcheck="false" placeholder=${t('settings.filter.hint')} .value=${this.filter}
          @input=${(e: Event) => (this.filter = (e.target as HTMLInputElement).value)} />
        <span class="count" part="count" role="status">${query === '' ? nothing : found === 0 ? t('settings.filter.none', { q: query }) : found === 1 ? t('settings.filter.count.one') : t('settings.filter.count.many', { n: found })}</span>
      </div>
      ${groups.map((g) => this.group(g, query !== ''))}`;
  }

  protected override render(): unknown {
    const t = this.t.bind(this);
    return html`<div class="settings" part="settings" aria-busy=${this.loading ? 'true' : 'false'}>
      <header class="head">
        <div class="title" role="heading" aria-level=${this.level}>${t('settings.title')}</div>
        <p class="intro">${t('settings.intro')}</p>
        <p class="intro" part="protects-about">${t('settings.protects.about')}</p>
      </header>
      ${this.error
        ? html`<p class="alert" role="alert">${this.error}</p>`
        : this.view === null
          ? html`<p class="empty">${t('settings.loading')}</p>`
          : this.body(this.view)}
    </div>`;
  }
}

define('vetoable-settings', VetoableSettings);

declare global {
  interface HTMLElementTagNameMap {
    'vetoable-settings': VetoableSettings;
  }
}
