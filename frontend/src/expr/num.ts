// Conversions numériques bas niveau : nombre -> texte, texte -> nombre, arrondis « .NET ».

import type { Culture } from './culture.ts';

/**
 * Arrondi décimal « demi loin de zéro » d'une valeur absolue, sur 15 chiffres significatifs
 * (comme .NET Framework / SSRS). Retourne une chaîne sans signe, ex. "1234.50".
 */
export function toFixedDec(x: number, decimals: number): string {
  if (!Number.isFinite(x)) return String(x);
  x = Math.abs(x);
  if (decimals < 0) decimals = 0;
  if (x === 0) return decimals > 0 ? '0.' + '0'.repeat(decimals) : '0';
  const m = /^(\d)\.(\d+)e([+-]\d+)$/.exec(x.toExponential(14));
  if (!m) return x.toFixed(decimals);
  let digs = m[1] + m[2];
  const intLen = parseInt(m[3], 10) + 1;
  const keep = intLen + decimals;
  let n: string;
  if (keep < 0) n = '0';
  else if (keep < digs.length) {
    const up = digs.charCodeAt(keep) >= 53;
    digs = digs.slice(0, keep);
    n = up ? (BigInt(digs || '0') + 1n).toString() : digs || '0';
  } else n = digs.padEnd(keep, '0');
  if (decimals === 0) return n;
  if (n.length <= decimals) n = n.padStart(decimals + 1, '0');
  return n.slice(0, n.length - decimals) + '.' + n.slice(n.length - decimals);
}

/** Insère le séparateur de milliers dans une chaîne de chiffres entière. */
export function groupDigits(intPart: string, sep: string): string {
  if (intPart.length <= 3) return intPart;
  let out = '';
  let c = 0;
  for (let i = intPart.length - 1; i >= 0; i--) {
    out = intPart[i] + out;
    if (++c % 3 === 0 && i > 0) out = sep + out;
  }
  return out;
}

/** Nombre -> texte « CStr » (aller-retour sur 15 chiffres, séparateur décimal de la culture). */
export function numToStr(n: number, cul?: Culture | null): string {
  if (Number.isNaN(n)) return 'NaN';
  if (n === Infinity) return 'Infinity';
  if (n === -Infinity) return '-Infinity';
  if (n === 0) return '0';
  let s: string;
  if (Number.isInteger(n) && Math.abs(n) < 1e15) s = String(n);
  else {
    s = String(Number(n.toPrecision(15)));
    const e = /^(-?[\d.]+)e([+-])(\d+)$/.exec(s);
    if (e) s = e[1] + 'E' + e[2] + (e[3].length < 2 ? '0' + e[3] : e[3]);
  }
  if (cul && cul.dec !== '.') s = s.replace('.', cul.dec);
  return s;
}

const NUM_RE = /^[+-]?(\d+\.?\d*|\.\d+)([eE][+-]?\d+)?$/;

/** Texte -> nombre selon la culture (null si invalide). */
export function parseNumber(s: string, cul?: Culture | null): number | null {
  let t = s.trim();
  if (t === '') return null;
  if (t.charCodeAt(0) === 38 /* & */) {
    const h = /^&H([0-9a-f]+)[&%]?$/i.exec(t);
    if (h) return parseInt(h[1], 16);
    const o = /^&O([0-7]+)[&%]?$/i.exec(t);
    if (o) return parseInt(o[1], 8);
    return null;
  }
  if (NUM_RE.test(t)) {
    // texte déjà « invariant » : en culture à virgule, "1.5" reste 1.5
    if (!cul || cul.dec === '.') return Number(t);
    if (!t.includes(cul.grp) && !t.includes(cul.dec)) return Number(t);
  }
  if (cul) {
    if (cul.grp === ' ' || cul.grp === ' ') t = t.replace(/[   ]/g, '');
    else if (t.includes(cul.grp)) t = t.split(cul.grp).join('');
    if (cul.dec !== '.') t = t.replace(cul.dec, '.');
  } else t = t.replace(/,/g, '');
  if (NUM_RE.test(t)) return Number(t);
  // parenthèses / signe final : "12-" "(12)"
  const neg = /^\((.+)\)$/.exec(t) ?? /^(.+)-$/.exec(t);
  if (neg && NUM_RE.test(neg[1])) return -Number(neg[1]);
  return null;
}

/** Fonction VB Val() : préfixe numérique invariant, 0 si aucun. */
export function valParse(s: string): number {
  const t = s.replace(/\s+/g, '');
  if (t.charCodeAt(0) === 38) {
    const h = /^&H([0-9a-f]+)/i.exec(t);
    if (h) return parseInt(h[1], 16);
    const o = /^&O([0-7]+)/i.exec(t);
    if (o) return parseInt(o[1], 8);
    return 0;
  }
  const m = /^[+-]?(\d+\.?\d*|\.\d+)([eE][+-]?\d+)?/.exec(t);
  return m ? Number(m[0]) : 0;
}

/** Arrondi « banquier » (au pair), comme Round/CInt de VB. */
export function bankersRound(x: number, decimals = 0): number {
  if (!Number.isFinite(x)) return x;
  if (decimals === 0) {
    const f = Math.floor(x);
    const d = x - f;
    if (d < 0.5) return f;
    if (d > 0.5) return f + 1;
    return f % 2 === 0 ? f : f + 1;
  }
  const p = Math.pow(10, decimals);
  const y = Number((x * p).toPrecision(15));
  return bankersRound(y, 0) / p;
}

/** Arrondi « demi loin de zéro » (Math.Round(x, n, MidpointRounding.AwayFromZero)). */
export function awayRound(x: number, decimals = 0): number {
  if (!Number.isFinite(x)) return x;
  const s = Math.sign(x);
  return s * Number(toFixedDec(x, decimals));
}
