// Read for <vetoable-settings> (ADR 0030 step 1): every setting in force, grouped for people. For people who hold the
// settings right; 403 for anyone else. It reads; nothing here changes a setting.
import type { Core } from './core.js';
import { arr, bool, get, isObj, num, str } from './normalize.js';
import { type Settings, type SettingsAttention, type SettingsGroup, type SettingsItem, type SettingsSection, type SettingsSource } from './shapes.js';
import { endpoints } from './endpoints.js';

const SOURCES: readonly SettingsSource[] = ['code', 'attribute', 'vetoable.json', 'appsettings', 'policy', 'default', 'fixed'];

function item(v: unknown): SettingsItem {
  const source = str(get(v, 'source'));
  const values = get(v, 'values');
  return {
    id: str(get(v, 'id')),
    label: str(get(v, 'label')),
    value: str(get(v, 'value')),
    // A source this version does not know is shown as the server sent it, not dropped.
    source: (SOURCES as readonly string[]).includes(source) ? (source as SettingsSource) : source,
    protects: bool(get(v, 'protects')),
    values: Array.isArray(values) ? values.map((x) => str(x)) : null,
    more: Math.max(0, num(get(v, 'more'))),
  };
}

function section(v: unknown): SettingsSection {
  return { id: str(get(v, 'id')), title: str(get(v, 'title')), items: arr(get(v, 'items')).filter(isObj).map(item) };
}

function group(v: unknown): SettingsGroup {
  return {
    id: str(get(v, 'id')),
    title: str(get(v, 'title')),
    about: str(get(v, 'about')),
    items: arr(get(v, 'items')).filter(isObj).map(item),
    sections: arr(get(v, 'sections')).filter(isObj).map(section),
  };
}

function attention(v: unknown): SettingsAttention {
  const kind = str(get(v, 'kind'));
  return { kind: kind === 'warning' || kind === 'advice' ? kind : 'note', text: str(get(v, 'text')) };
}

export function normalizeSettings(v: unknown): Settings {
  return {
    degraded: bool(get(v, 'degraded')),
    attention: arr(get(v, 'attention')).filter(isObj).map(attention).filter((a) => a.text !== ''),
    groups: arr(get(v, 'groups')).filter(isObj).map(group),
  };
}

/** GET /settings: what needs attention, then the groups. */
export async function getSettings(core: Core): Promise<Settings> {
  const { body } = await core.transport.send(endpoints.getSettings, {});
  return normalizeSettings(body);
}
