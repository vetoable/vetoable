// <vetoable-agents agent="agent:assistant" for="me">: what an assistant may do and what it sees (design §2, window 8).
// Anyone sees what the assistant sees acting for them. An administrator (the server says so: GET /agents answers them
// and 403s anyone else) also sees every profile and may pick a person to see the assistant acting for them. Everything is
// a read; the raw answers of the tools are shown byte for byte.
import { html, nothing, type PropertyDeclarations, type PropertyValues } from 'lit';
import { ApiError, type AgentProfile, type AgentView } from '@vetoable/client';
import { VetoableElement, define } from '../base.js';
import { theme } from '../theme.js';
import { sharedStyles } from '../shared.js';
import { agentsStyles } from './styles.js';
import { agentView } from './view.js';

const DEFAULT_AGENT = 'agent:assistant';

export class VetoableAgents extends VetoableElement {
  static override styles = [theme, sharedStyles, agentsStyles];

  static override properties: PropertyDeclarations = {
    agent: { reflect: true },
    forWhom: { attribute: 'for', reflect: true },
    profiles: { state: true },
    admin: { state: true },
    view: { state: true },
    loading: { state: true },
    error: { state: true },
  };

  /** The assistant to show first; default the first declared profile, else "agent:assistant". */
  declare agent: string | null;
  /** "me" (default) or a person's id (administrators). */
  declare forWhom: string | null;
  declare protected profiles: AgentProfile[];
  /** null until the server answered whether this person may see the profiles. */
  declare protected admin: boolean | null;
  declare protected view: AgentView | null;
  declare protected loading: boolean;
  declare protected error: string | null;

  private generation = 0;

  constructor() {
    super();
    this.agent = null;
    this.forWhom = null;
    this.profiles = [];
    this.admin = null;
    this.view = null;
    this.loading = true;
    this.error = null;
  }

  override connectedCallback(): void {
    super.connectedCallback();
    void this.loadProfiles();
  }

  protected override willUpdate(changed: PropertyValues<this>): void {
    if ((changed.has('agent') || changed.has('forWhom')) && this.admin !== null) void this.loadView();
  }

  /**
   * The profiles are for administrators: /meta says first whether this person is one, so nobody else gets a 403 in the
   * console for asking (QA pass 6 P17). A server without /meta, or one that says no, shows the view only.
   */
  private async loadProfiles(): Promise<void> {
    let administer = false;
    try {
      administer = (await this.api.meta())?.can.administer ?? false;
    } catch {
      administer = false;
    }
    if (!administer) {
      this.admin = false;
      this.profiles = [];
      this.agent ??= DEFAULT_AGENT;
      await this.loadView();
      return;
    }
    try {
      this.profiles = await this.api.listAgents();
      this.admin = true;
      this.agent ??= this.profiles.find((p) => p.id !== '*')?.id ?? DEFAULT_AGENT;
    } catch (e) {
      this.admin = false;
      this.profiles = [];
      if (!(e instanceof ApiError && e.status === 403)) this.errorText(e); // tell the host; the view below still works
      this.agent ??= DEFAULT_AGENT;
    }
    await this.loadView();
  }

  /** Read what the agent sees acting for the chosen person (a read: no gesture). */
  async loadView(): Promise<void> {
    const gen = ++this.generation;
    this.loading = true;
    this.error = null;
    try {
      const forWhom = this.admin && this.forWhom && this.forWhom !== 'me' ? this.forWhom : undefined;
      const v = await this.api.getAgentView(this.agent ?? DEFAULT_AGENT, forWhom);
      if (gen === this.generation) this.view = v;
    } catch (e) {
      if (gen !== this.generation) return;
      this.view = null;
      this.error =
        e instanceof ApiError && e.status === 404
          ? this.t('agents.gone')
          : e instanceof ApiError && e.status === 403
            ? this.admin && this.forWhom && this.forWhom !== 'me' && !(await this.notStaff())
              ? this.t('agents.forbidden')
              : this.readErrorText(e)
            : this.errorText(e).text;
    } finally {
      if (gen === this.generation) this.loading = false;
    }
  }

  private pickPerson(e: SubmitEvent): void {
    e.preventDefault();
    const v = String(new FormData(e.currentTarget as HTMLFormElement).get('for') ?? '').trim();
    this.forWhom = v === '' ? null : v;
  }

  private profilesList(): unknown {
    const t = this.t.bind(this);
    return html`<section class="profiles" part="profiles" aria-labelledby="ph">
      <div id="ph" class="sub" role="heading" aria-level=${this.subLevel}>${t('agents.profiles')}</div>
      <ul>
        ${this.profiles.map((p) => {
          const body = html`<span class="name">${p.id === '*' ? t('agents.default.name') : p.name}</span>
            <span class="tag">${p.source === 'default' ? t('agents.default.source') : t('agents.declared')}</span>
            <span class="muted">${p.actions.length > 0 ? t('agents.may-ask', { list: p.actions.join(', ') }) : t('agents.may-ask.none')}</span>
            <span class="muted">${p.entities === null ? t('agents.reads.all') : t('agents.reads', { list: p.entities.join(', ') })}</span>`;
          return html`<li>
            <button type="button" class="profile" part="profile" aria-current=${this.agent === p.id ? 'true' : 'false'} @click=${() => (this.agent = p.id)}>
              ${body}
            </button>
          </li>`;
        })}
      </ul>
      <form class="for" @submit=${(e: SubmitEvent) => this.pickPerson(e)}>
        <label>
          <span>${t('agents.for')}</span>
          <input name="for" .value=${this.forWhom && this.forWhom !== 'me' ? this.forWhom : ''} placeholder=${t('agents.for.hint')} autocomplete="off" />
        </label>
        <button type="submit" class="btn" part="button">${t('agents.for.show')}</button>
      </form>
    </section>`;
  }

  protected override render(): unknown {
    const t = this.t.bind(this);
    const w = { ...this.words, server: (x: Parameters<VetoableElement['server']>[0]) => this.server(x), level: this.subLevel };
    return html`<div class="agents" part="agents">
      <header class="head">
        <div class="title" role="heading" aria-level=${this.level}>${t('agents.title')}</div>
      </header>
      <div class=${this.admin ? 'body admin' : 'body'}>
        ${this.admin ? this.profilesList() : nothing}
        <div class="right" aria-busy=${this.loading ? 'true' : 'false'}>
          ${this.error
            ? html`<p class="alert" role="alert">${this.error}</p>`
            : this.view
              ? agentView(w, this.view)
              : html`<p class="empty">${t('loading')}</p>`}
        </div>
      </div>
    </div>`;
  }
}

define('vetoable-agents', VetoableAgents);

declare global {
  interface HTMLElementTagNameMap {
    'vetoable-agents': VetoableAgents;
  }
}
