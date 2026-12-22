import type { ReactNode } from 'react';
import type { Persona } from '../personas';
import { Avatar } from './Avatar';
import { AppTag } from './Parts';

/** One window = one person. The owner bar is always visible and cannot be changed. */
export function WindowFrame({
  persona,
  app,
  children,
  className = '',
  yourApp = false,
}: {
  persona: Persona;
  app: string;
  children: ReactNode;
  className?: string;
  /** The window is the customer's own app: show the "Your app" tag. */
  yourApp?: boolean;
}) {
  return (
    <section className={`win ${className}`} aria-label={`${app} — ${persona.name}, ${persona.role}`} data-persona={persona.key}>
      <header className="win-owner">
        <Avatar persona={persona} />
        <span className="win-who">
          <b>{persona.name}</b> <span className="win-role">· {persona.role}</span>
        </span>
        <span className="win-app">{app}</span>
        {yourApp && <AppTag />}
      </header>
      <div className="win-body">{children}</div>
    </section>
  );
}
