// Only what the E2E config needs from Node (no @types/node dependency).
declare const process: { env: Record<string, string | undefined> };
