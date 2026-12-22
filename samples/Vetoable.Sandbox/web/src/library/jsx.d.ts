// The library's tags in JSX (React 19 passes unknown props to custom elements as properties when they have one).
import type { VetoableClient } from '@vetoable/elements';
import type { DetailedHTMLProps, HTMLAttributes } from 'react';

type Tag<P = object> = DetailedHTMLProps<HTMLAttributes<HTMLElement>, HTMLElement> & P & { theme?: 'light' | 'dark'; 'heading-level'?: number };

declare module 'react' {
  namespace JSX {
    interface IntrinsicElements {
      'vetoable-root': Tag<{ client?: VetoableClient; 'base-url'?: string; currency?: string }>;
      'vetoable-inbox': Tag<{ selected?: string | null; detail?: 'inline' | 'none'; limit?: number }>;
      'vetoable-changes': Tag<{ view?: 'all' | 'waiting-for-me' | 'mine'; status?: string; selected?: string | null; detail?: 'inline' | 'none'; limit?: number }>;
      'vetoable-change': Tag<{ 'change-id'?: string | null; compact?: boolean }>;
      'vetoable-record-badge': Tag<{ entity: string }>;
      'vetoable-record-history': Tag<{ entity: string; limit?: number }>;
      'vetoable-audit': Tag;
      'vetoable-agent-runs': Tag<{ mine?: boolean; detail?: 'inline' | 'none' }>;
      'vetoable-agent-run': Tag<{ 'run-id'?: string | null }>;
      'vetoable-agents': Tag;
      'vetoable-chat': Tag;
    }
  }
}
