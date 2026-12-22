// The people of the sandbox. A window gets one persona as a constant: there is
// no "sign in as" anywhere. `as` is the X-Sandbox-As header that window sends.
import type { PersonId } from './api/types';

export interface Persona {
  key: 'laurence' | 'jordan' | 'priya' | 'nora' | 'marcus';
  name: string;
  first: string;
  role: string;
  as: PersonId | null;
  look: { bg: string; skin: string; hair: string; style: 'short' | 'long' | 'bun' | 'curly' | 'bald' };
}

export const PERSONAS = {
  laurence: {
    key: 'laurence', name: 'Laurence Lebihan', first: 'Laurence', role: "customer · Bon app'", as: null,
    look: { bg: '#f6d7b0', skin: '#f1c9a5', hair: '#3b2a20', style: 'long' },
  },
  jordan: {
    key: 'jordan', name: 'Jordan Ellis', first: 'Jordan', role: 'customer · Alfreds Futterkiste', as: null,
    look: { bg: '#cfe3f7', skin: '#f3d3b8', hair: '#c9a15a', style: 'bun' },
  },
  priya: {
    key: 'priya', name: 'Priya Raman', first: 'Priya', role: 'Support', as: 'priya',
    look: { bg: '#d6ecd2', skin: '#c68e62', hair: '#1f1a17', style: 'short' },
  },
  nora: {
    key: 'nora', name: 'Nora Lind', first: 'Nora', role: 'Store manager', as: 'nora',
    look: { bg: '#f9d3da', skin: '#a8714f', hair: '#14100e', style: 'long' },
  },
  marcus: {
    key: 'marcus', name: 'Marcus Bell', first: 'Marcus', role: 'Operations lead', as: 'marcus',
    look: { bg: '#e2dcf5', skin: '#6f4a33', hair: '#1a1411', style: 'curly' },
  },
} as const satisfies Record<string, Persona>;

export type PersonaKey = keyof typeof PERSONAS;

/** The customer who owns an order (the shop window shows them). */
export function customerFor(orderId: number): Persona {
  return orderId === 10248 ? PERSONAS.jordan : PERSONAS.laurence;
}
