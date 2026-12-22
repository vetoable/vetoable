// <vetoable-console>: the ready-made Vetoable section a host maps with one line (MapVetoableConsole, ADR 0016 §20). A left
// navigation (tabs on a phone) and hash routes over the windows themselves (product map §3, spec §4): Inbox (Waiting for
// you · Asked by you · Done), Assistant, History, and under a line Admin - What the assistant sees, Assistant activity,
// How the assistant is doing, Log integrity & export, Settings - each only when /meta says it is mapped and this person may use it. read-only makes it a
// viewer for auditors: its windows show no write button (a view - the server's rights decide what a person may do). No
// brand of its own: the host's font and colours (the windows' host-blend), a heading and a back-to-the-app link the host
// sets. It decides nothing and writes nothing itself.
import { css, html, nothing, type PropertyDeclarations } from 'lit';
import type { Meta, MetaExtension } from '@vetoable/client';
import { VetoableElement, define } from '../base.js';
import { theme } from '../theme.js';
import type { MessageKey } from '../messages.js';
import '../changes/vetoable-changes.js';
import '../audit/vetoable-audit.js';
import '../runs/vetoable-agent-runs.js';
import '../agents/vetoable-agents.js';
import '../review/vetoable-review-record.js';
import '../settings/vetoable-settings.js';
import '../chat/vetoable-chat.js';
import { loadExtensionModule } from './extension-module.js';

export type ConsoleSection = 'inbox' | 'assistant' | 'history' | 'admin-agents' | 'admin-activity' | 'admin-review' | 'admin-log' | 'admin-settings';
const ORDER: readonly ConsoleSection[] = ['inbox', 'assistant', 'history', 'admin-agents', 'admin-activity', 'admin-review', 'admin-log', 'admin-settings'];
const ADMIN: readonly ConsoleSection[] = ['admin-agents', 'admin-activity', 'admin-review', 'admin-log', 'admin-settings'];
/** The routes before the product map (14.12): an old link still lands where its window is now. */
const OLD: Readonly<Record<string, string>> = { approvals: 'inbox', chat: 'assistant', log: 'admin-log', activity: 'admin-activity', agents: 'admin-agents' };

export type InboxTab = 'waiting' | 'mine' | 'done';
const TABS: readonly InboxTab[] = ['waiting', 'mine', 'done'];
/** What Done and History list: decided suggestions, newest first. */
const DONE = 'Approved,Applied,Rejected,Withdrawn,Stale,Expired,Failed';
const HISTORY = 'Applied,Rejected,Withdrawn,Stale';

/** The sections this person may use, by what /meta says is mapped and allowed (and none that writes when read-only). */
export function sectionsFor(meta: Meta | null, readOnly: boolean): ConsoleSection[] {
  if (!meta) return ['inbox'];
  const on = (f: string) => meta.features[f] !== false;
  return ORDER.filter((s) => {
    switch (s) {
      case 'inbox':
      case 'history':
        return on('changes');
      case 'assistant':
        return meta.features.chat === true && !readOnly;
      // Admin: only for the people who own the system, each by its own right (product map §3).
      case 'admin-agents':
        return meta.features.agents === true && meta.can.administer;
      case 'admin-activity':
        return meta.features.agentRuns === true && meta.can.viewAgentRuns;
      case 'admin-review':
        return meta.features.reviewRecord === true && meta.can.viewReviewRecord;
      case 'admin-log':
        return meta.features.audit === true && meta.can.readAudit;
      // Every setting in force, read-only (ADR 0030): only when the server maps it and this person holds the settings right.
      case 'admin-settings':
        return meta.features.settings === true && meta.can.viewSettings === true;
    }
  });
}

/** A page of its own (the served console): the host's body keeps its own style; only an unstyled page gets ours. */
const PAGE = new CSSStyleSheet();
PAGE.replaceSync(':where(html) { color-scheme: inherit } :where(body) { margin: 0; font: 16px/1.5 system-ui, -apple-system, "Segoe UI", sans-serif }');

export class VetoableConsole extends VetoableElement {
  static override properties: PropertyDeclarations = {
    heading: {},
    appPath: { attribute: 'app-path' },
    readOnly: { attribute: 'read-only', type: Boolean, reflect: true },
    page: { type: Boolean },
    meta: { state: true },
    loaded: { state: true },
    current: { state: true },
    currentExt: { state: true },
    extLoaded: { state: true },
    tab: { state: true },
    chosen: { state: true },
    earlier: { state: true },
  };

  static override styles = [
    theme,
    css`
      :host {
        min-height: 100%;
      }
      .console {
        background: var(--_page);
        color: var(--_ink);
        display: grid;
        grid-template-columns: 220px minmax(0, 1fr);
        grid-template-rows: auto 1fr;
        min-height: 100%;
      }
      .top {
        grid-column: 1 / -1;
        display: flex;
        flex-wrap: wrap;
        gap: 8px 16px;
        align-items: baseline;
        justify-content: space-between;
        padding: 16px 22px;
        border-bottom: 1px solid var(--_line);
      }
      .brand {
        margin: 0;
        font-size: var(--_lg);
        font-weight: 500;
        font-family: var(--_voice);
      }
      .tag {
        margin-left: 8px;
        padding: 2px 6px;
        border: 1px solid var(--_line);
        border-radius: var(--_radius-code);
        font-size: var(--_xs);
        font-weight: 600;
        color: var(--_muted);
        vertical-align: middle;
      }
      .who {
        display: flex;
        gap: 16px;
        align-items: baseline;
      }
      .me {
        font-size: var(--_sm);
        color: var(--_muted);
      }
      .me b {
        color: var(--_ink);
        font-weight: 600;
      }
      .admin {
        margin: 16px 0 4px;
        padding: 12px 12px 0;
        border-top: 1px solid var(--_line);
        font-size: var(--_xs);
        font-weight: 600;
        letter-spacing: 0.08em;
        text-transform: uppercase;
        color: var(--_muted);
      }
      .tabs {
        display: flex;
        flex-wrap: wrap;
        gap: 4px;
        margin: 0 0 16px;
        padding: 0;
        list-style: none;
        border-bottom: 1px solid var(--_line);
      }
      .tabs a {
        display: inline-flex;
        align-items: center;
        min-height: var(--_tap);
        padding: 0 12px;
        color: var(--_muted);
        text-decoration: none;
        font-weight: 500;
      }
      .tabs a[aria-current='page'] {
        color: var(--_ink);
        box-shadow: inset 0 -3px 0 var(--_accent);
        font-weight: 600;
      }
      .earlier {
        margin: 22px 0 0;
      }
      .earlier summary {
        cursor: pointer;
        color: var(--_muted);
        font-size: var(--_sm);
      }
      .back {
        color: var(--_accent);
        font-size: var(--_sm);
        font-weight: 600;
      }
      nav {
        padding: 16px 12px;
        border-right: 1px solid var(--_line);
      }
      nav ul {
        list-style: none;
        margin: 0;
        padding: 0;
        display: grid;
        gap: 4px;
      }
      nav a {
        display: flex;
        align-items: center;
        min-height: var(--_tap);
        padding: 0 12px;
        border-radius: var(--_radius);
        color: var(--_ink);
        text-decoration: none;
        font-weight: 500;
      }
      nav a:hover {
        background: var(--_soft);
      }
      nav a[aria-current='page'] {
        background: var(--_soft);
        box-shadow: inset 3px 0 0 var(--_accent);
        font-weight: 600;
      }
      main {
        min-width: 0;
        padding: 22px;
      }
      .say {
        margin: 0;
        padding: 22px;
        color: var(--_muted);
      }
      /* A phone, or a narrow host: the navigation becomes a row of tabs under the heading. */
      @container (max-width: 640px) {
        .console {
          grid-template-columns: minmax(0, 1fr);
          grid-template-rows: auto auto 1fr;
        }
        nav {
          padding: 8px 12px;
          border-right: 0;
          border-bottom: 1px solid var(--_line);
          overflow-x: auto;
          /* More items to the right (Admin): the strip fades at its edge, so it reads as one that scrolls. */
          mask-image: linear-gradient(to right, #000 calc(100% - 40px), transparent);
          scrollbar-width: thin;
        }
        nav[data-end] {
          mask-image: none;
        }
        nav ul {
          display: flex;
          gap: 4px;
        }
        nav a {
          white-space: nowrap;
        }
        .admin {
          margin: 0 0 0 8px;
          padding: 0 0 0 12px;
          border-top: 0;
          border-left: 1px solid var(--_line);
          align-self: center;
        }
        nav a[aria-current='page'] {
          box-shadow: inset 0 -3px 0 var(--_accent);
        }
        main {
          padding: 16px 12px;
        }
      }
    `,
  ];

  /** The heading (the host's title; "Vetoable" by default). */
  declare heading: string | null;
  /** A back-to-the-app link. */
  declare appPath: string | null;
  /** A viewer for auditors: no write button anywhere. A view, not a permission: give read-only people no approval rights. */
  declare readOnly: boolean;
  /** It is the page (the served console): an unstyled page gets a plain system font and no margin. */
  declare page: boolean;
  declare protected meta: Meta | null;
  declare protected loaded: boolean;
  declare protected current: ConsoleSection | null;
  /** A section a package added (#/ext/{id}), when the route names one. */
  declare protected currentExt: string | null;
  /** Extension ids whose module is loaded ('failed' when it was not). */
  declare protected extLoaded: Record<string, 'loading' | 'ok' | 'failed'>;
  declare protected tab: InboxTab;
  /** A suggestion named in the route (#/inbox/{id}, from "Open in Inbox ↗"): opened in the Inbox. */
  declare protected chosen: string | null;
  /** My earlier conversations, when the server lists them (null: it does not - then the runs window). */
  declare protected earlier: { id: string; createdAt: string | null; title: string | null }[] | null;

  private readonly onHash = () => this.readHash();

  constructor() {
    super();
    this.heading = null;
    this.appPath = null;
    this.readOnly = false;
    this.page = false;
    this.meta = null;
    this.loaded = false;
    this.current = null;
    this.currentExt = null;
    this.extLoaded = {};
    this.tab = 'waiting';
    this.chosen = null;
    this.earlier = null;
  }

  override connectedCallback(): void {
    super.connectedCallback();
    if (this.page && !document.adoptedStyleSheets.includes(PAGE)) document.adoptedStyleSheets = [PAGE, ...document.adoptedStyleSheets];
    addEventListener('hashchange', this.onHash);
    this.readHash();
    void this.api
      .meta()
      .catch(() => null)
      .then((m) => {
        this.meta = m;
        this.loaded = true;
        if (m?.features.chat === true)
          void this.api.listConversations(20).then(
            (list) => (this.earlier = list),
            () => (this.earlier = null),
          );
      });
  }

  override disconnectedCallback(): void {
    super.disconnectedCallback();
    removeEventListener('hashchange', this.onHash);
  }

  /** #/inbox/mine, #/history, #/admin/log - and the old #/approvals, #/chat, #/log, as where they are now. */
  private readHash(): void {
    const path = location.hash.replace(/^#\/?/, '');
    const [head = '', sub = ''] = path.split('/');
    const id = (head === 'admin' ? `admin-${sub}` : (OLD[head] ?? head)) as ConsoleSection;
    this.currentExt = head === 'ext' && sub ? decodeURIComponent(sub) : null;
    this.current = this.currentExt === null && ORDER.includes(id) ? id : null;
    this.tab = head === 'inbox' && TABS.includes(sub as InboxTab) ? (sub as InboxTab) : 'waiting';
    this.chosen = head === 'inbox' && sub && !TABS.includes(sub as InboxTab) ? decodeURIComponent(sub) : null;
  }

  protected get sections(): ConsoleSection[] {
    return sectionsFor(this.meta, this.readOnly);
  }

  /** Sections of packages this person may use (the server left out the ones whose right they lack); none in a viewer that must not write. */
  private extensions(): MetaExtension[] {
    return this.meta?.extensions ?? [];
  }

  /**
   * A package's section (ADR 0026 point 10): its module is imported once, from this origin only, and its custom element is shown.
   * It decides nothing for the core: it is one more window, and the server checks its rights on every request.
   */
  private extension(x: MetaExtension): unknown {
    const state = this.extLoaded[x.id];
    if (state === undefined) {
      // Not inside this render: a property set while rendering would not draw again.
      queueMicrotask(() => {
        if (this.extLoaded[x.id] !== undefined) return;
        this.extLoaded = { ...this.extLoaded, [x.id]: 'loading' };
        void this.loadExtension(x);
      });
    }
    if (state === 'failed') return html`<p class="say" role="alert">${this.t('console.ext.failed')}</p>`;
    if (state !== 'ok') return html`<p class="say" role="status">${this.t('loading')}</p>`;
    const el = document.createElement(x.element);
    if (this.readOnly) el.setAttribute('read-only', '');
    if (this.baseUrl) el.setAttribute('base-url', this.baseUrl);
    return el;
  }

  private async loadExtension(x: MetaExtension): Promise<void> {
    this.extLoaded = { ...this.extLoaded, [x.id]: (await loadExtensionModule(x)) ? 'ok' : 'failed' };
  }

  private inbox(): unknown {
    const t = this.t.bind(this);
    const toMine = () => (location.hash = '#/inbox/mine');
    const list =
      this.tab === 'mine'
        ? html`<vetoable-changes view="mine" detail="inline" heading-level="2"></vetoable-changes>`
        : this.tab === 'done'
          ? html`<vetoable-changes view="all" status=${DONE} detail="inline" heading-level="2"></vetoable-changes>`
          : html`<vetoable-inbox heading-level="2" .selected=${this.chosen} @vetoable-open-mine=${toMine}></vetoable-inbox>`;
    return html`<ul class="tabs" part="tabs" aria-label=${t('console.section.inbox')}>
        ${TABS.map(
          (tab) => html`<li><a href=${tab === 'waiting' ? '#/inbox' : `#/inbox/${tab}`} aria-current=${tab === this.tab ? 'page' : nothing}>${t(`console.inbox.${tab}` as MessageKey)}</a></li>`,
        )}
      </ul>
      ${list}`;
  }

  private section(s: ConsoleSection): unknown {
    switch (s) {
      case 'inbox':
        return this.inbox();
      case 'assistant':
        return html`<vetoable-chat heading-level="2"></vetoable-chat>
          ${this.earlier && this.earlier.length > 1
            ? html`<details class="earlier" part="earlier"><summary>${this.t('console.assistant.earlier')}</summary>
                <ul class="conversations">
                  ${this.earlier.slice(1).map(
                    (c) => html`<li><button type="button" class="linkish" part="conversation" @click=${() => this.continueWith(c.id)}>${c.title ?? this.t('console.assistant.untitled')}</button>
                      ${c.createdAt ? html`<span class="me">${new Date(c.createdAt).toLocaleDateString()}</span>` : nothing}</li>`,
                  )}
                </ul></details>`
            : this.earlier === null && this.meta?.features.agentRuns === true
              ? html`<details class="earlier"><summary>${this.t('console.assistant.earlier')}</summary><vetoable-agent-runs mine heading-level="2"></vetoable-agent-runs></details>`
              : nothing}`;
      case 'history':
        return html`<vetoable-changes view="all" status=${HISTORY} detail="inline" heading-level="2"></vetoable-changes>`;
      case 'admin-agents':
        return html`<vetoable-agents heading-level="2"></vetoable-agents>`;
      case 'admin-activity':
        return html`<vetoable-agent-runs heading-level="2"></vetoable-agent-runs>`;
      case 'admin-review':
        return html`<vetoable-review-record heading-level="2"></vetoable-review-record>`;
      case 'admin-log':
        return html`<vetoable-audit heading-level="2"></vetoable-audit>`;
      case 'admin-settings':
        return html`<vetoable-settings heading-level="2"></vetoable-settings>`;
    }
  }

  /** An earlier conversation becomes the current one: the chat reads it. */
  private continueWith(id: string): void {
    const chat = this.renderRoot.querySelector('vetoable-chat');
    if (!chat) return;
    chat.conversationId = id;
    void chat.loadHistory(id);
  }

  /** Scrolled to the end of a phone's strip: nothing more to the right, no fade. */
  private scrolled(nav: HTMLElement): void {
    nav.toggleAttribute('data-end', nav.scrollLeft + nav.clientWidth >= nav.scrollWidth - 2);
  }

  /**
   * A section's link, clicked: shown in this click, not on the hashchange that follows (which may not come - the same
   * hash again, or a host that handles links itself). The link still sets the address, for Back and a reload.
   */
  private go(e: MouseEvent, s: ConsoleSection): void {
    if (e.button !== 0 || e.metaKey || e.ctrlKey || e.shiftKey || e.altKey) return; // a new tab: the browser's
    this.current = s;
    this.tab = 'waiting';
    this.chosen = null;
  }

  private href(s: ConsoleSection): string {
    return s.startsWith('admin-') ? `#/admin/${s.slice(6)}` : `#/${s}`;
  }

  protected override render(): unknown {
    const t = this.t.bind(this);
    const sections = this.sections;
    const exts = this.extensions();
    const ext = this.currentExt ? exts.find((x) => x.id === this.currentExt) ?? null : null;
    const shown = ext ? null : this.current && sections.includes(this.current) ? this.current : (sections[0] ?? null);
    const me = this.meta?.me;
    const body = !this.loaded
      ? html`<p class="say" role="status">${t('loading')}</p>`
      : this.meta && !me
        ? html`<p class="say" role="status">${t('console.signed-out')}</p>`
        : me && !me.staff
          ? html`<p class="say" role="status">${t('error.staff-only')}</p>`
          : ext
            ? html`<vetoable-root base-url=${this.baseUrl ?? nothing} ?read-only=${this.readOnly}>${this.extension(ext)}</vetoable-root>`
            : shown
              ? html`<vetoable-root base-url=${this.baseUrl ?? nothing} ?read-only=${this.readOnly}>${this.section(shown)}</vetoable-root>`
              : html`<p class="say" role="status">${t('console.nothing')}</p>`;
    return html`<div class="console" part="console">
      <header class="top">
        <h1 class="brand" part="heading"><slot name="heading">${this.heading || t('console.title')}</slot>${this.readOnly
            ? html`<span class="tag">${t('console.read-only')}</span>`
            : nothing}</h1>
        <div class="who">
          ${me?.name ? html`<span class="me" part="me">${t('console.signed-in')} <b>${me.name}</b></span>` : nothing}
          ${this.appPath ? html`<a class="back" part="back" href=${this.appPath}>← ${t('console.back')}</a>` : nothing}
        </div>
      </header>
      <nav part="nav" aria-label=${t('console.nav')} @scroll=${(e: Event) => this.scrolled(e.currentTarget as HTMLElement)}>
        <ul>
          ${[...sections.filter((s) => !ADMIN.includes(s)).map((s) => ({ s, x: null as MetaExtension | null })), ...exts.filter((x) => x.group !== 'admin').map((x) => ({ s: null as ConsoleSection | null, x })),
            ...sections.filter((s) => ADMIN.includes(s)).map((s) => ({ s, x: null as MetaExtension | null })), ...exts.filter((x) => x.group === 'admin').map((x) => ({ s: null as ConsoleSection | null, x }))].map(
            (item, i, all) => {
              const admin = item.s ? ADMIN.includes(item.s) : item.x!.group === 'admin';
              const before = all[i - 1];
              const beforeAdmin = before ? (before.s ? ADMIN.includes(before.s) : before.x!.group === 'admin') : false;
              return html`${admin && !beforeAdmin ? html`<li class="admin" part="admin">${t('console.admin')}</li>` : nothing}
              ${item.s
                ? html`<li><a href=${this.href(item.s)} aria-current=${item.s === shown ? 'page' : nothing} @click=${(e: MouseEvent) => this.go(e, item.s!)}>${t(`console.section.${item.s}` as MessageKey)}</a></li>`
                : html`<li><a href=${`#/ext/${encodeURIComponent(item.x!.id)}`} aria-current=${item.x === ext ? 'page' : nothing} @click=${() => { this.currentExt = item.x!.id; }}>${item.x!.title}</a></li>`}`;
            },
          )}
        </ul>
      </nav>
      <main part="main" id="main" aria-label=${ext ? ext.title : shown ? t(`console.section.${shown}` as MessageKey) : t('console.title')}>${body}</main>
    </div>`;
  }
}

define('vetoable-console', VetoableConsole);

declare global {
  interface HTMLElementTagNameMap {
    'vetoable-console': VetoableConsole;
  }
}
