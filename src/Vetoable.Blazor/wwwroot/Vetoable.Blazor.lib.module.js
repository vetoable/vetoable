// Vetoable.Blazor's JS initializer, loaded by Blazor itself (a file, not an inline script; CSP-friendly): the windows' DOM
// events become Blazor events whose event args are the event's detail (VetoableEvents.cs).
const EVENTS = [
  'vetoable-open',
  'vetoable-open-run',
  'vetoable-decided',
  'vetoable-error',
  'vetoable-conversation',
  'vetoable-message-sent',
];

const registered = new WeakSet();

/** Registers the windows' events once per Blazor instance. */
export function registerVetoableEvents(blazor) {
  if (!blazor || registered.has(blazor)) return;
  registered.add(blazor);
  for (const name of EVENTS) {
    blazor.registerCustomEventType(name, {
      createEventArgs: (event) => ({ ...(event.detail ?? {}) }),
    });
  }
}

// Blazor Web App
export function afterWebStarted(blazor) {
  registerVetoableEvents(blazor);
}

// Blazor Server and WebAssembly (standalone)
export function afterStarted(blazor) {
  registerVetoableEvents(blazor);
}
