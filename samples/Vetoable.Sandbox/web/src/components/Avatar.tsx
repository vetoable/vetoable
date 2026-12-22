import type { Persona } from '../personas';

/** Illustrated avatar (not a photo): head, hair, shoulders on a coloured disc. */
export function Avatar({ persona, size = 36 }: { persona: Persona; size?: number }) {
  const { bg, skin, hair, style } = persona.look;
  return (
    <svg className="avatar" width={size} height={size} viewBox="0 0 40 40" aria-hidden="true">
      <circle cx="20" cy="20" r="20" fill={bg} />
      <path d="M7 38c1-8 6-11 13-11s12 3 13 11" fill={hair === '#14100e' ? '#7a3b52' : '#3d4a5c'} />
      {style === 'long' && <path d="M10 22c-1-10 4-15 10-15s11 5 10 15l-2 6H12z" fill={hair} />}
      {style === 'bun' && <circle cx="20" cy="7" r="4.5" fill={hair} />}
      <circle cx="20" cy="18" r="8" fill={skin} />
      {style === 'short' && <path d="M12 16c0-6 4-8 8-8s8 2 8 8c-2-3-5-4-8-4s-6 1-8 4z" fill={hair} />}
      {style === 'bun' && <path d="M12 17c0-6 4-8.5 8-8.5s8 2.5 8 8.5c-3-3-13-3-16 0z" fill={hair} />}
      {style === 'long' && <path d="M12 17c1-6 4-8 8-8s7 2 8 8c-3-4-13-4-16 0z" fill={hair} />}
      {style === 'curly' && (
        <g fill={hair}>
          <circle cx="13" cy="13" r="3.5" /><circle cx="17" cy="10" r="3.5" /><circle cx="22" cy="10" r="3.5" /><circle cx="27" cy="13" r="3.5" />
        </g>
      )}
      <circle cx="17" cy="19" r="1" fill="#1b1b1b" />
      <circle cx="23" cy="19" r="1" fill="#1b1b1b" />
      <path d="M17.5 22.5c1.5 1.2 3.5 1.2 5 0" stroke="#1b1b1b" strokeWidth="1" fill="none" strokeLinecap="round" />
    </svg>
  );
}
