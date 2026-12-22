// A small checker for the subset of JSON Schema that openapi/vetoable.json uses (type incl. arrays of types, required,
// properties, items, enum, $ref). Enough to hold the test fixtures to the spec without another dependency.
type Schema = {
  description?: string;
  $ref?: string;
  type?: string | string[];
  required?: string[];
  properties?: Record<string, Schema>;
  items?: Schema;
  enum?: unknown[];
};

export function check(spec: unknown, schema: Schema, value: unknown, path = '$'): string[] {
  if (schema.$ref) {
    const name = schema.$ref.replace('#/components/schemas/', '');
    const target = (spec as { components: { schemas: Record<string, Schema> } }).components.schemas[name];
    if (!target) return [`${path}: unknown $ref ${schema.$ref}`];
    return check(spec, target, value, path);
  }
  const errors: string[] = [];
  if (schema.type) {
    const types = Array.isArray(schema.type) ? schema.type : [schema.type];
    const actual = value === null ? 'null' : Array.isArray(value) ? 'array' : Number.isInteger(value) ? 'integer' : typeof value;
    const ok = types.some((t) => t === actual || (t === 'number' && actual === 'integer'));
    if (!ok) return [`${path}: expected ${types.join('|')}, got ${actual}`];
  }
  if (schema.enum && !schema.enum.includes(value)) errors.push(`${path}: ${JSON.stringify(value)} not in enum`);
  if (value && typeof value === 'object' && !Array.isArray(value)) {
    const o = value as Record<string, unknown>;
    for (const r of schema.required ?? []) if (!(r in o)) errors.push(`${path}: missing ${r}`);
    for (const [k, s] of Object.entries(schema.properties ?? {})) if (k in o) errors.push(...check(spec, s, o[k], `${path}.${k}`));
  }
  if (Array.isArray(value) && schema.items) value.forEach((v, i) => errors.push(...check(spec, schema.items!, v, `${path}[${i}]`)));
  return errors;
}
