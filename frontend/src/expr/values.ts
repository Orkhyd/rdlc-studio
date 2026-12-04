// Modèle de valeurs VB : conversions (CStr, CDbl, CBool, CDate…) et comparaisons.

import type { Culture } from './culture.ts';
import { getCulture } from './culture.ts';
import { dateToStr, fromOADate, parseDateStr, toOADate } from './dates.ts';
import { bankersRound, numToStr, parseNumber } from './num.ts';

export class VbError extends Error {
  constructor(message: string) {
    super(message);
    this.name = 'VbError';
  }
}

/** Collection `Fields` passée en paramètre (ex. Code.LoadDataDict(Fields)). */
export interface FieldsCollection {
  readonly __fields: true;
  get(name: string): unknown;
  has(name: string): boolean;
}

export function isFieldsCollection(v: unknown): v is FieldsCollection {
  return typeof v === 'object' && v !== null && (v as FieldsCollection).__fields === true;
}

/** Dictionnaire / liste .NET émulés (Code : Dictionary, Hashtable, List…). */
export class VbDict {
  map = new Map<string, unknown>();
  keys = new Map<string, unknown>();
  kind: string;
  constructor(kind = 'dictionary') {
    this.kind = kind;
  }
  static k(key: unknown): string {
    return typeof key === 'string' ? key : String(key);
  }
}

export class VbList {
  items: unknown[] = [];
  kind: string;
  constructor(kind = 'list') {
    this.kind = kind;
  }
}

export class VbStringBuilder {
  s = '';
}

const DEFAULT_CULTURE = getCulture('en-US');

function tsToStr(ms: number): string {
  const neg = ms < 0;
  let a = Math.abs(Math.trunc(ms / 1000));
  const d = Math.floor(a / 86400);
  a -= d * 86400;
  const p2 = (n: number): string => String(n).padStart(2, '0');
  const hms = `${p2(Math.floor(a / 3600))}:${p2(Math.floor((a % 3600) / 60))}:${p2(a % 60)}`;
  return (neg ? '-' : '') + (d ? `${d}.` : '') + hms;
}

export function cultureOf(c?: Culture | string | null): Culture {
  if (!c) return DEFAULT_CULTURE;
  return typeof c === 'string' ? getCulture(c) : c;
}

export function toStr(v: unknown, cul?: Culture | null): string {
  switch (typeof v) {
    case 'string': return v;
    case 'number': return numToStr(v, cul);
    case 'boolean': return v ? 'True' : 'False';
    case 'undefined': return '';
    default:
      if (v === null) return '';
      if (v instanceof Date) return dateToStr(v, cul ?? DEFAULT_CULTURE);
      if (v instanceof Uint8Array) return 'System.Byte[]';
      if (Array.isArray(v)) return 'System.Object[]';
      if (v instanceof VbStringBuilder) return v.s;
      if ((v as { __ts?: boolean }).__ts === true) return tsToStr((v as unknown as { ms: number }).ms);
      return String(v);
  }
}

/** Conversion numérique tolérante (null -> 0, vide -> 0, booléen -> -1/0). */
export function toNum(v: unknown, cul?: Culture | null): number {
  switch (typeof v) {
    case 'number': return v;
    case 'boolean': return v ? -1 : 0;
    case 'string': {
      if (v === '') return 0;
      const n = parseNumber(v, cul);
      if (n === null) throw new VbError(`La conversion de la chaîne "${v.length > 32 ? v.slice(0, 32) + '…' : v}" en type 'Double' n'est pas valide.`);
      return n;
    }
    case 'undefined': return 0;
    default:
      if (v === null) return 0;
      if (v instanceof Date) return toOADate(v);
      throw new VbError(`La conversion d'un objet de type ${typeName(v)} en type 'Double' n'est pas valide.`);
  }
}

/** Retourne le nombre ou null si la valeur n'est pas numérique (pas d'exception). */
export function tryNum(v: unknown, cul?: Culture | null): number | null {
  switch (typeof v) {
    case 'number': return v;
    case 'boolean': return v ? -1 : 0;
    case 'string': return v === '' ? null : parseNumber(v, cul);
    default: return null;
  }
}

export function toBool(v: unknown): boolean {
  switch (typeof v) {
    case 'boolean': return v;
    case 'number': return v !== 0;
    case 'string': {
      const l = v.trim().toLowerCase();
      if (l === 'true') return true;
      if (l === 'false' || l === '') return false;
      const n = parseNumber(v);
      if (n === null) throw new VbError(`La conversion de la chaîne "${v}" en type 'Boolean' n'est pas valide.`);
      return n !== 0;
    }
    default: return v != null;
  }
}

export function toDate(v: unknown, cul?: Culture | null): Date {
  if (v instanceof Date) return v;
  if (typeof v === 'string') {
    const d = parseDateStr(v, cul ?? DEFAULT_CULTURE);
    if (!d) throw new VbError(`La conversion de la chaîne "${v}" en type 'Date' n'est pas valide.`);
    return d;
  }
  if (typeof v === 'number') return fromOADate(v);
  if (v == null) return new Date(1, 0, 1);
  throw new VbError(`La conversion en type 'Date' n'est pas valide.`);
}

/** CInt / CLng : arrondi au pair. */
export function toInt(v: unknown, cul?: Culture | null): number {
  return bankersRound(toNum(v, cul));
}

export function typeName(v: unknown): string {
  if (v === null || v === undefined) return 'Nothing';
  switch (typeof v) {
    case 'string': return 'String';
    case 'number': return Number.isInteger(v) && Math.abs(v) < 2147483648 ? 'Integer' : 'Double';
    case 'boolean': return 'Boolean';
    default:
      if (v instanceof Date) return 'Date';
      if (v instanceof Uint8Array) return 'Byte()';
      if (Array.isArray(v)) return 'Object()';
      if (v instanceof VbDict) return v.kind === 'hashtable' ? 'Hashtable' : 'Dictionary';
      if (v instanceof VbList) return 'List';
      return 'Object';
  }
}

export function isNumericValue(v: unknown, cul?: Culture | null): boolean {
  if (typeof v === 'number') return true;
  if (typeof v === 'boolean') return true;
  if (typeof v === 'string') return v.trim() !== '' && parseNumber(v, cul) !== null;
  return false;
}

export function isDateValue(v: unknown, cul?: Culture | null): boolean {
  if (v instanceof Date) return true;
  if (typeof v === 'string') return parseDateStr(v, cul ?? DEFAULT_CULTURE) !== null;
  return false;
}

/** Comparaison binaire de chaînes (ordinale). */
export function cmpStr(a: string, b: string): number {
  return a < b ? -1 : a > b ? 1 : 0;
}

/**
 * Compare deux valeurs à la VB (late binding tolérant) ; NaN si incomparables.
 * Nothing prend la valeur par défaut de l'autre type.
 */
export function compareValues(a: unknown, b: unknown, cul?: Culture | null): number {
  if (a === undefined) a = null;
  if (b === undefined) b = null;
  const ta = typeof a;
  const tb = typeof b;
  if (ta === 'number' && tb === 'number') return (a as number) < (b as number) ? -1 : (a as number) > (b as number) ? 1 : (a as number) === (b as number) ? 0 : NaN;
  if (ta === 'string' && tb === 'string') return cmpStr(a as string, b as string);
  if (a === null && b === null) return 0;
  if (a === null) {
    if (tb === 'string') return cmpStr('', b as string);
    if (tb === 'boolean') return b ? -1 : 0;
    if (tb === 'number') return 0 < (b as number) ? -1 : 0 > (b as number) ? 1 : 0;
    if (b instanceof Date) return -1;
    return -1;
  }
  if (b === null) return -compareValues(b, a, cul);
  if (a instanceof Date && b instanceof Date) {
    const x = a.getTime(), y = b.getTime();
    return x < y ? -1 : x > y ? 1 : 0;
  }
  if (a instanceof Date || b instanceof Date) {
    const x = a instanceof Date ? a : tryDate(a, cul);
    const y = b instanceof Date ? b : tryDate(b, cul);
    if (!x || !y) return NaN;
    return x.getTime() < y.getTime() ? -1 : x.getTime() > y.getTime() ? 1 : 0;
  }
  if (ta === 'boolean' && tb === 'boolean') return a === b ? 0 : a ? 1 : -1;
  if (ta === 'boolean' || tb === 'boolean') {
    // booléen vs chaîne "True"/"False" ou nombre
    const x = ta === 'boolean' ? (a as boolean) : tryBool(a);
    const y = tb === 'boolean' ? (b as boolean) : tryBool(b);
    if (x === null || y === null) return NaN;
    return x === y ? 0 : x ? 1 : -1;
  }
  // nombre vs chaîne
  if (ta === 'number' && tb === 'string') {
    const y = parseNumber(b as string, cul);
    if (y === null) return cmpStr(toStr(a, cul), b as string);
    return (a as number) < y ? -1 : (a as number) > y ? 1 : 0;
  }
  if (ta === 'string' && tb === 'number') {
    const x = parseNumber(a as string, cul);
    if (x === null) return cmpStr(a as string, toStr(b, cul));
    return x < (b as number) ? -1 : x > (b as number) ? 1 : 0;
  }
  return a === b ? 0 : NaN;
}

function tryDate(v: unknown, cul?: Culture | null): Date | null {
  if (typeof v === 'string') return parseDateStr(v, cul ?? DEFAULT_CULTURE);
  if (typeof v === 'number') return fromOADate(v);
  return null;
}

function tryBool(v: unknown): boolean | null {
  if (typeof v === 'number') return v !== 0;
  if (typeof v === 'string') {
    const l = v.toLowerCase();
    if (l === 'true') return true;
    if (l === 'false') return false;
    const n = parseNumber(v);
    return n === null ? null : n !== 0;
  }
  return null;
}

export function valuesEqual(a: unknown, b: unknown, cul?: Culture | null): boolean {
  return compareValues(a, b, cul) === 0;
}

/** Convertit une valeur interne en ExprValue publique (tableaux -> texte, etc.). */
export function sanitize(v: unknown): string | number | boolean | Date | null | undefined | Uint8Array {
  if (v === null || v === undefined) return v as null | undefined;
  switch (typeof v) {
    case 'string':
    case 'number':
    case 'boolean': return v;
    default:
      if (v instanceof Date || v instanceof Uint8Array) return v;
      if (Array.isArray(v)) return v.map((x) => toStr(x)).join(', ');
      return toStr(v);
  }
}
