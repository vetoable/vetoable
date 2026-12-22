// A small drawing of each tableware product on the shop's order page, instead of a grey placeholder. Decorative only
// (the product's name is next to it). Line drawings in the sandbox's own tokens, so they follow the palette and the theme.
type Kind = 'vase' | 'glass' | 'cup' | 'bowl' | 'plate' | 'napkin';

function kindOf(product: string): Kind {
  const p = product.toLowerCase();
  if (p.includes('vase')) return 'vase';
  if (p.includes('glass')) return 'glass';
  if (p.includes('cup')) return 'cup';
  if (p.includes('bowl')) return 'bowl';
  if (p.includes('plate')) return 'plate';
  return 'napkin';
}

const SHAPES: Record<Kind, string[]> = {
  vase: ['M18 9h12c-3 8 7 11 7 19 0 6-4 10-9 11h-8c-5-1-9-5-9-11 0-8 10-11 7-19Z', 'M14 25q10 4 20 0'],
  glass: ['M16 9h16c2 12-1 17-8 18-7-1-10-6-8-18Z', 'M24 27v10M17 38h14'],
  cup: ['M13 18h18v9a9 9 0 0 1-18 0Z', 'M31 21h3a3 3 0 0 1 0 6h-3', 'M10 39h24'],
  bowl: ['M8 22h32c0 9-7 15-16 15S8 31 8 22Z', 'M18 37h12'],
  plate: ['M24 12a13 13 0 1 1 0 26 13 13 0 0 1 0-26Z', 'M24 17a8 8 0 1 1 0 16 8 8 0 0 1 0-16Z'],
  napkin: ['M9 25 26 15l13 11-17 11Z', 'M9 21 26 11l13 11-17 11Z', 'M15 20l10 9M21 16l10 9'],
};

export function ProductIcon({ product }: { product: string }) {
  const kind = kindOf(product);
  return (
    <svg className="product-icon" data-kind={kind} viewBox="0 0 48 48" width="40" height="40" fill="none" aria-hidden="true">
      <rect width="48" height="48" rx="10" fill="var(--stone)" />
      <ellipse cx="24" cy="41" rx="13" ry="1.8" fill="var(--line)" />
      {SHAPES[kind].map((d, i) => (
        <path key={d} d={d} fill={i === 0 ? 'var(--surface)' : 'none'} stroke="var(--grey)" strokeWidth="1.6" strokeLinejoin="round" strokeLinecap="round" />
      ))}
    </svg>
  );
}
