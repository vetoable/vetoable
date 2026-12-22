// Server JSON → SPA types (shapes of samples/Vetoable.Sandbox). Tolerant on
// purpose: camelCase or PascalCase, ids as numbers or strings. Status words
// map to the screen's words; an unknown word is shown as it came, never
// replaced by a different word.
// Split by resource (review §7); this file only re-exports.
export * from './normalize/changes';
export * from './normalize/shop';
export * from './normalize/feed';
export * from './normalize/session';
