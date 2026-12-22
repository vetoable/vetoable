// Shapes the SPA works with, reconciled with the sandbox host (samples/Vetoable.Sandbox,
// branch s5/sandbox-screen). Everything the server sends passes through ./normalize.ts
// first, so a renamed field on the server means touching normalize.ts only.

// Split by resource (review §7); this file only re-exports.
export type * from './types/shop';
export type * from './types/changes';
export type * from './types/feed';
export type * from './types/results';
export type * from './types/api';
