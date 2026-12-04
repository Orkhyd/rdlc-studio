// Propriétés et méthodes .NET courantes sur les valeurs (String, Date, tableaux, Dictionary…).

import { getCulture } from './culture.ts';
import type { Env } from './env.ts';
import { dateAdd, daysInMonth, dayOfYear, formatDateStandard, mkDate } from './dates.ts';
import { formatWith } from './format.ts';
import { bankersRound } from './num.ts';
import { VbDict, VbError, VbList, VbStringBuilder, compareValues, isFieldsCollection, toNum, toStr, typeName, valuesEqual } from './values.ts';
import type { FieldsCollection } from './values.ts';

export interface TimeSpan {
  __ts: true;
  ms: number;
}

function isTs(v: unknown): v is TimeSpan {
  return typeof v === 'object' && v !== null && (v as TimeSpan).__ts === true;
}

export function mkTs(ms: number): TimeSpan {
  return { __ts: true, ms };
}

const WS = /^[\s ﻿]+|[\s ﻿]+$/g;

function charsArg(a: unknown[]): string[] | null {
  if (a.length === 0) return null;
  const out: string[] = [];
  for (const x of a) {
    if (Array.isArray(x)) for (const y of x) out.push(String(y));
    else if (typeof x === 'string') out.push(...x);
  }
  return out.length ? out : null;
}

function trimChars(s: string, chars: string[] | null, start: boolean, end: boolean): string {
  if (!chars) {
    if (start && end) return s.replace(WS, '');
    if (start) return s.replace(/^[\s ﻿]+/, '');
    return s.replace(/[\s ﻿]+$/, '');
  }
  let i = 0;
  let j = s.length;
  if (start) while (i < j && chars.includes(s[i])) i++;
  if (end) while (j > i && chars.includes(s[j - 1])) j--;
  return s.slice(i, j);
}

function strCmpMode(a: unknown[], idx: number): boolean {
  // StringComparison.OrdinalIgnoreCase (5), CurrentCultureIgnoreCase (1), InvariantCultureIgnoreCase (3)
  const m = a[idx];
  return typeof m === 'number' && (m === 1 || m === 3 || m === 5);
}

function range(name: string, ok: boolean): void {
  if (!ok) throw new VbError(`Argument hors limites dans ${name}`);
}

const STRING_METHODS = new Set([
  'tostring', 'toupper', 'tolower', 'toupperinvariant', 'tolowerinvariant', 'trim', 'trimstart', 'trimend', 'substring', 'replace',
  'contains', 'startswith', 'endswith', 'indexof', 'lastindexof', 'split', 'padleft', 'padright', 'insert', 'remove', 'equals',
  'compareto', 'tochararray', 'length', 'chars', 'isnullorempty', 'normalize', 'indexofany', 'count',
]);

/** Lecture de propriété (sans parenthèses). */
export function getProp(obj: unknown, l: string, env: Env): unknown {
  if (obj === null || obj === undefined) {
    if (l === 'length' || l === 'count') return 0;
    if (l === 'value') return null;
    throw new VbError(`Référence d'objet non définie (propriété « ${l} » sur Nothing)`);
  }
  if (typeof obj === 'string') {
    if (l === 'length') return obj.length;
    if (l === 'value') return obj;
  } else if (typeof obj === 'number') {
    if (l === 'value') return obj;
  } else if (obj instanceof Date) {
    switch (l) {
      case 'year': return obj.getFullYear();
      case 'month': return obj.getMonth() + 1;
      case 'day': return obj.getDate();
      case 'hour': return obj.getHours();
      case 'minute': return obj.getMinutes();
      case 'second': return obj.getSeconds();
      case 'millisecond': return obj.getMilliseconds();
      case 'dayofweek': return obj.getDay();
      case 'dayofyear': return dayOfYear(obj);
      case 'date': return mkDate(obj.getFullYear(), obj.getMonth(), obj.getDate());
      case 'timeofday': return mkTs(((obj.getHours() * 60 + obj.getMinutes()) * 60 + obj.getSeconds()) * 1000 + obj.getMilliseconds());
      case 'ticks': return obj.getTime() * 10000;
      case 'value': return obj;
    }
  } else if (Array.isArray(obj)) {
    if (l === 'length' || l === 'count') return obj.length;
  } else if (obj instanceof Uint8Array) {
    if (l === 'length' || l === 'count') return obj.length;
  } else if (obj instanceof VbDict) {
    if (l === 'count') return obj.map.size;
    if (l === 'keys') return [...obj.keys.values()];
    if (l === 'values') return [...obj.map.values()];
  } else if (obj instanceof VbList) {
    if (l === 'count' || l === 'length') return obj.items.length;
  } else if (obj instanceof VbStringBuilder) {
    if (l === 'length') return obj.s.length;
  } else if (isTs(obj)) {
    switch (l) {
      case 'days': return Math.trunc(obj.ms / 86400000);
      case 'hours': return Math.trunc(obj.ms / 3600000) % 24;
      case 'minutes': return Math.trunc(obj.ms / 60000) % 60;
      case 'seconds': return Math.trunc(obj.ms / 1000) % 60;
      case 'milliseconds': return obj.ms % 1000;
      case 'totaldays': return obj.ms / 86400000;
      case 'totalhours': return obj.ms / 3600000;
      case 'totalminutes': return obj.ms / 60000;
      case 'totalseconds': return obj.ms / 1000;
      case 'totalmilliseconds': return obj.ms;
      case 'ticks': return obj.ms * 10000;
    }
  } else if (isFieldsCollection(obj)) {
    if (l === 'count') return 0;
  } else if (typeof obj === 'boolean') {
    if (l === 'value') return obj;
  }
  // propriété appelée sans parenthèses = méthode sans argument (ex. x.ToString)
  return callMethod(obj, l, [], env);
}

/** Appel de méthode d'instance. */
export function callMethod(obj: unknown, l: string, a: unknown[], env0: Env): unknown {
  // CultureInfo.InvariantCulture passé en dernier argument (ToString("N2", CultureInfo.InvariantCulture))
  const last = a[a.length - 1];
  let env = env0;
  if (a.length > 1 && last && typeof last === 'object' && '__culture' in (last as object)) {
    env = { ...env0, cul: getCulture((last as { __culture: string }).__culture) };
    a = a.slice(0, -1);
  }
  const cul = env.cul;
  if (obj === null || obj === undefined) {
    if (STRING_METHODS.has(l)) obj = '';
    else if (l === 'tostring') return '';
    else if (l === 'equals') return a[0] === null || a[0] === undefined;
    else throw new VbError(`Référence d'objet non définie (méthode « ${l} » sur Nothing)`);
  }
  if (typeof obj === 'string') return stringMethod(obj, l, a, env);
  if (typeof obj === 'number') {
    switch (l) {
      case 'tostring': return a.length && a[0] !== null && a[0] !== undefined && typeof a[0] === 'string' ? formatWith(obj, a[0], cul) : toStr(obj, cul);
      case 'equals': return valuesEqual(obj, a[0], cul);
      case 'compareto': return compareValues(obj, a[0], cul);
      case 'gethashcode': return obj | 0;
      case 'isnan': return Number.isNaN(obj);
    }
  } else if (typeof obj === 'boolean') {
    if (l === 'tostring') return toStr(obj);
    if (l === 'equals') return obj === a[0];
  } else if (obj instanceof Date) return dateMethod(obj, l, a, env);
  else if (Array.isArray(obj)) return arrayMethod(obj, l, a, env);
  else if (obj instanceof Uint8Array) {
    if (l === 'tostring') return 'System.Byte[]';
    if (l === 'toarray') return obj;
  } else if (obj instanceof VbDict) return dictMethod(obj, l, a);
  else if (obj instanceof VbList) return listMethod(obj, l, a, env);
  else if (obj instanceof VbStringBuilder) {
    switch (l) {
      case 'append': obj.s += toStr(a[0], cul); return obj;
      case 'appendline': obj.s += toStr(a[0], cul) + '\r\n'; return obj;
      case 'tostring': return obj.s;
      case 'clear': obj.s = ''; return obj;
    }
  } else if (isTs(obj)) {
    if (l === 'tostring') return String(obj.ms / 1000);
  } else if (isFieldsCollection(obj)) return fieldsMethod(obj, l, a);
  if (l === 'tostring') return toStr(obj, cul);
  if (l === 'gettype') return typeName(obj);
  throw new VbError(`La méthode « ${l} » n'est pas prise en charge pour le type ${typeName(obj)}`);
}

function fieldsMethod(f: FieldsCollection, l: string, a: unknown[]): unknown {
  if (l === 'item') return f.get(String(a[0]));
  throw new VbError(`La méthode « ${l} » n'est pas prise en charge pour Fields`);
}

function stringMethod(s: string, l: string, a: unknown[], env: Env): unknown {
  const cul = env.cul;
  switch (l) {
    case 'tostring': return s;
    case 'length': return s.length;
    case 'toupper':
    case 'toupperinvariant': return s.toUpperCase();
    case 'tolower':
    case 'tolowerinvariant': return s.toLowerCase();
    case 'trim': return trimChars(s, charsArg(a), true, true);
    case 'trimstart': return trimChars(s, charsArg(a), true, false);
    case 'trimend': return trimChars(s, charsArg(a), false, true);
    case 'substring': {
      const st = bankersRound(toNum(a[0], cul));
      range('Substring', st >= 0 && st <= s.length);
      if (a.length > 1) {
        const n = bankersRound(toNum(a[1], cul));
        range('Substring', n >= 0 && st + n <= s.length);
        return s.substr(st, n);
      }
      return s.slice(st);
    }
    case 'replace': {
      const f = toStr(a[0], cul);
      if (f === '') throw new VbError('La chaîne à remplacer ne peut pas être vide.');
      return s.split(f).join(toStr(a[1], cul));
    }
    case 'contains': return a[1] !== undefined && strCmpMode(a, 1) ? s.toLowerCase().includes(toStr(a[0], cul).toLowerCase()) : s.includes(toStr(a[0], cul));
    case 'startswith': return strCmpMode(a, 1) ? s.toLowerCase().startsWith(toStr(a[0], cul).toLowerCase()) : s.startsWith(toStr(a[0], cul));
    case 'endswith': return strCmpMode(a, 1) ? s.toLowerCase().endsWith(toStr(a[0], cul).toLowerCase()) : s.endsWith(toStr(a[0], cul));
    case 'indexof': {
      const start = typeof a[1] === 'number' ? a[1] : 0;
      return s.indexOf(toStr(a[0], cul), start);
    }
    case 'lastindexof': return s.lastIndexOf(toStr(a[0], cul));
    case 'indexofany': {
      const cs = charsArg([a[0]]) ?? [];
      for (let i = 0; i < s.length; i++) if (cs.includes(s[i])) return i;
      return -1;
    }
    case 'split': {
      const seps = charsArg(a.filter((x) => typeof x === 'string' || Array.isArray(x)));
      if (!seps) return s.split(/\s+/);
      const all = a.filter((x) => typeof x === 'string');
      // Split(String) : séparateur chaîne complète ; Split(Char()) : l'un des caractères
      let parts: string[];
      if (all.length === 1 && !Array.isArray(a[0]) && (all[0] as string).length !== 1) parts = s.split(all[0] as string);
      else if (seps.length === 1) parts = s.split(seps[0]);
      else parts = s.split(new RegExp('[' + seps.map((c) => c.replace(/[\\\]^-]/g, '\\$&')).join('') + ']'));
      if (a.some((x) => x === 1 || x === 3)) parts = parts.filter((p) => p !== '');
      return parts;
    }
    case 'padleft': return s.padStart(toNum(a[0], cul), a[1] === undefined ? ' ' : toStr(a[1], cul)[0]);
    case 'padright': return s.padEnd(toNum(a[0], cul), a[1] === undefined ? ' ' : toStr(a[1], cul)[0]);
    case 'insert': {
      const i = toNum(a[0], cul);
      range('Insert', i >= 0 && i <= s.length);
      return s.slice(0, i) + toStr(a[1], cul) + s.slice(i);
    }
    case 'remove': {
      const i = toNum(a[0], cul);
      range('Remove', i >= 0 && i <= s.length);
      return a.length > 1 ? s.slice(0, i) + s.slice(i + toNum(a[1], cul)) : s.slice(0, i);
    }
    case 'equals': return strCmpMode(a, 1) ? s.toLowerCase() === toStr(a[0], cul).toLowerCase() : s === a[0];
    case 'compareto': return s < toStr(a[0], cul) ? -1 : s > toStr(a[0], cul) ? 1 : 0;
    case 'tochararray': return [...s];
    case 'chars': return s[toNum(a[0], cul)] ?? '';
    case 'count': return s.length;
    case 'normalize': return s.normalize();
    case 'gettype': return 'String';
    case 'isnullorempty': return s === '';
  }
  throw new VbError(`La méthode « ${l} » n'est pas prise en charge pour le type String`);
}

function dateMethod(d: Date, l: string, a: unknown[], env: Env): unknown {
  const cul = env.cul;
  const n = (i: number): number => toNum(a[i], cul);
  switch (l) {
    case 'tostring':
      if (typeof a[0] === 'string') return formatWith(d, a[0], cul);
      return toStr(d, cul);
    case 'toshortdatestring': return formatDateStandard(d, 'd', cul);
    case 'tolongdatestring': return formatDateStandard(d, 'D', cul);
    case 'toshorttimestring': return formatDateStandard(d, 't', cul);
    case 'tolongtimestring': return formatDateStandard(d, 'T', cul);
    case 'adddays': return dateAdd('d', n(0), d);
    case 'addmonths': return dateAdd('m', n(0), d);
    case 'addyears': return dateAdd('yyyy', n(0), d);
    case 'addhours': return dateAdd('h', n(0), d);
    case 'addminutes': return dateAdd('n', n(0), d);
    case 'addseconds': return dateAdd('s', n(0), d);
    case 'subtract': {
      const o = a[0];
      if (o instanceof Date) return mkTs(o.getTime() > d.getTime() ? -(o.getTime() - d.getTime()) : d.getTime() - o.getTime());
      throw new VbError('Subtract : argument de type Date attendu');
    }
    case 'equals': return a[0] instanceof Date && a[0].getTime() === d.getTime();
    case 'compareto': return compareValues(d, a[0], cul);
    case 'daysinmonth': return daysInMonth(d.getFullYear(), d.getMonth());
  }
  throw new VbError(`La méthode « ${l} » n'est pas prise en charge pour le type Date`);
}

function arrayMethod(arr: unknown[], l: string, a: unknown[], env: Env): unknown {
  switch (l) {
    case 'contains': return arr.some((x) => valuesEqual(x, a[0], env.cul));
    case 'indexof': return arr.findIndex((x) => valuesEqual(x, a[0], env.cul));
    case 'getupperbound': return arr.length - 1;
    case 'getlowerbound': return 0;
    case 'length':
    case 'count': return arr.length;
    case 'tostring': return 'System.Object[]';
    case 'first': return arr[0] ?? null;
    case 'last': return arr[arr.length - 1] ?? null;
    case 'toarray':
    case 'tolist': return arr;
    case 'getvalue': return arr[toNum(a[0], env.cul)] ?? null;
    case 'clone': return arr.slice();
    case 'reverse': return arr.slice().reverse();
  }
  throw new VbError(`La méthode « ${l} » n'est pas prise en charge pour un tableau`);
}

function dictMethod(d: VbDict, l: string, a: unknown[]): unknown {
  const k = a.length ? VbDict.k(a[0]) : '';
  switch (l) {
    case 'containskey':
    case 'contains': return d.map.has(k);
    case 'containsvalue': return [...d.map.values()].some((v) => v === a[0]);
    case 'item': return d.map.has(k) ? d.map.get(k) : null;
    case 'add':
      if (d.map.has(k)) throw new VbError(`Une entrée avec la même clé existe déjà (${k}).`);
      d.map.set(k, a[1]); d.keys.set(k, a[0]);
      return null;
    case 'remove': {
      const had = d.map.delete(k);
      d.keys.delete(k);
      return had;
    }
    case 'clear': d.map.clear(); d.keys.clear(); return null;
    case 'count': return d.map.size;
    case 'tostring': return 'System.Collections.Generic.Dictionary';
  }
  throw new VbError(`La méthode « ${l} » n'est pas prise en charge pour Dictionary`);
}

function listMethod(li: VbList, l: string, a: unknown[], env: Env): unknown {
  const n = (i: number): number => toNum(a[i], env.cul);
  switch (l) {
    case 'add': li.items.push(a[0]); return li.items.length - 1;
    case 'count': return li.items.length;
    case 'item': return li.items[n(0)] ?? null;
    case 'contains': return li.items.some((x) => valuesEqual(x, a[0], env.cul));
    case 'indexof': return li.items.findIndex((x) => valuesEqual(x, a[0], env.cul));
    case 'clear': li.items.length = 0; return null;
    case 'insert': li.items.splice(n(0), 0, a[1]); return null;
    case 'removeat': li.items.splice(n(0), 1); return null;
    case 'remove': {
      const i = li.items.findIndex((x) => valuesEqual(x, a[0], env.cul));
      if (i >= 0) li.items.splice(i, 1);
      return i >= 0;
    }
    case 'toarray': return li.items.slice();
    case 'tostring': return 'System.Collections.Generic.List';
  }
  throw new VbError(`La méthode « ${l} » n'est pas prise en charge pour List`);
}

/** String.Format / composite formatting : {0}, {0:N2}, {0,10}. */
export function formatComposite(fmt: string, args: unknown[], env: Env): string {
  return fmt.replace(/\{\{|\}\}|\{(\d+)(?:,(-?\d+))?(?::([^}]*))?\}/g, (m, idx: string | undefined, align: string | undefined, f: string | undefined) => {
    if (m === '{{') return '{';
    if (m === '}}') return '}';
    const i = parseInt(idx as string, 10);
    if (i >= args.length) throw new VbError("L'index (de base zéro) doit être supérieur ou égal à zéro et inférieur à la taille de la liste d'arguments.");
    const v = args[i];
    let s = f ? formatWith(v as never, f, env.cul) : toStr(v, env.cul);
    if (align) {
      const w = parseInt(align, 10);
      s = w >= 0 ? s.padStart(w) : s.padEnd(-w);
    }
    return s;
  });
}
