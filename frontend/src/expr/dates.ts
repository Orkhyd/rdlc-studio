// Dates : analyse, formats .NET (standard et personnalisés), DateAdd / DateDiff / DatePart.
// Toutes les dates sont manipulées en « heure murale » locale (getters locaux).

import type { Culture } from './culture.ts';
import { getCulture } from './culture.ts';

export function pad(n: number, w = 2): string {
  const s = String(Math.abs(n));
  return (n < 0 ? '-' : '') + (s.length >= w ? s : '0'.repeat(w - s.length) + s);
}

export function daysInMonth(y: number, m0: number): number {
  return new Date(y, m0 + 1, 0).getDate();
}

/** Construit une date locale (années 0-99 conservées telles quelles). */
export function mkDate(y: number, m0: number, d: number, h = 0, mi = 0, s = 0, ms = 0): Date {
  const dt = new Date(2000, 0, 1, h, mi, s, ms);
  dt.setFullYear(y, m0, d);
  return dt;
}

function validYMD(y: number, m: number, d: number): boolean {
  return m >= 1 && m <= 12 && d >= 1 && y >= 1 && y <= 9999 && d <= daysInMonth(y, m - 1);
}

function parseTimePart(t: string): { h: number; mi: number; s: number; ms: number } | null {
  const m = /^(\d{1,2}):(\d{2})(?::(\d{2})(?:[.,](\d{1,7}))?)?\s*(AM|PM|am|pm)?$/.exec(t.trim());
  if (!m) return null;
  let h = +m[1];
  const mi = +m[2];
  const s = m[3] ? +m[3] : 0;
  const ms = m[4] ? Math.round(Number('0.' + m[4]) * 1000) : 0;
  if (m[5]) {
    const pm = m[5].toLowerCase() === 'pm';
    if (h < 1 || h > 12) return null;
    if (pm && h < 12) h += 12;
    else if (!pm && h === 12) h = 0;
  }
  if (h > 23 || mi > 59 || s > 59) return null;
  return { h, mi, s, ms };
}

function monthIndex(name: string): number {
  const n = name.toLowerCase().replace(/\.$/, '');
  for (const c of ['en-US', 'fr-FR', 'de-DE']) {
    const cu = getCulture(c);
    for (let i = 0; i < 12; i++) {
      const full = cu.months[i].toLowerCase();
      const short = cu.monthsShort[i].toLowerCase().replace(/\.$/, '');
      if (n === full || n === short) return i;
    }
  }
  return -1;
}

/** Analyse tolérante d'une date : ISO, formats de la culture, noms de mois. */
export function parseDateStr(input: string, cul: Culture): Date | null {
  const s = input.trim();
  if (!s) return null;
  // ISO 8601
  let m = /^(\d{4})-(\d{1,2})-(\d{1,2})(?:[T ](\d{1,2}):(\d{2})(?::(\d{2})(?:[.,](\d{1,7}))?)?)?\s*(?:Z|[+-]\d{2}:?\d{2})?$/.exec(s);
  if (m) {
    const y = +m[1], mo = +m[2], d = +m[3];
    if (!validYMD(y, mo, d)) return null;
    const h = m[4] ? +m[4] : 0, mi = m[5] ? +m[5] : 0, se = m[6] ? +m[6] : 0;
    if (h > 23 || mi > 59 || se > 59) return null;
    const ms = m[7] ? Math.round(Number('0.' + m[7]) * 1000) : 0;
    return mkDate(y, mo - 1, d, h, mi, se, ms);
  }
  // date numérique + heure optionnelle
  m = /^(\d{1,4})[/.-](\d{1,2})[/.-](\d{1,4})(?:[ T]+(.+))?$/.exec(s);
  if (m) {
    let a = +m[1], b = +m[2], c = +m[3];
    let y: number, mo: number, d: number;
    const monthFirst = /^M/.test(cul.shortDate);
    if (m[1].length === 4) { y = a; mo = b; d = c; }
    else {
      y = c;
      if (y < 100) y += y > 29 ? 1900 : 2000;
      if (monthFirst && a <= 12) { mo = a; d = b; }
      else if (!monthFirst && b <= 12) { d = a; mo = b; }
      else if (a > 12) { d = a; mo = b; }
      else { mo = a; d = b; }
    }
    a = b = c = 0;
    if (!validYMD(y, mo, d)) return null;
    let tp = { h: 0, mi: 0, s: 0, ms: 0 };
    if (m[4]) {
      const t = parseTimePart(m[4]);
      if (!t) return null;
      tp = t;
    }
    return mkDate(y, mo - 1, d, tp.h, tp.mi, tp.s, tp.ms);
  }
  // "15 janvier 2020" / "January 15, 2020" (+ heure)
  m = /^(\d{1,2})(?:er)?\s+([^\d\s,]+)\.?,?\s+(\d{4})(?:[ T]+(.+))?$/.exec(s);
  let dd = 0, mm = -1, yy = 0, tpart: string | undefined;
  if (m) { dd = +m[1]; mm = monthIndex(m[2]); yy = +m[3]; tpart = m[4]; }
  else {
    m = /^([^\d\s,]+)\.?\s+(\d{1,2}),?\s+(\d{4})(?:[ T]+(.+))?$/.exec(s);
    if (m) { dd = +m[2]; mm = monthIndex(m[1]); yy = +m[3]; tpart = m[4]; }
  }
  if (m && mm >= 0 && validYMD(yy, mm + 1, dd)) {
    let tp = { h: 0, mi: 0, s: 0, ms: 0 };
    if (tpart) {
      const t = parseTimePart(tpart);
      if (!t) return null;
      tp = t;
    }
    return mkDate(yy, mm, dd, tp.h, tp.mi, tp.s, tp.ms);
  }
  // heure seule
  const t = parseTimePart(s);
  if (t) return mkDate(1899, 11, 30, t.h, t.mi, t.s, t.ms);
  return null;
}

/** Date OLE (jours depuis le 30/12/1899). */
export function fromOADate(n: number): Date {
  const days = Math.floor(n);
  const frac = n - days;
  const d = mkDate(1899, 11, 30 + days);
  d.setMilliseconds(Math.round(frac * 86400000));
  return d;
}

export function toOADate(d: Date): number {
  const base = Date.UTC(1899, 11, 30);
  const loc = Date.UTC(d.getFullYear(), d.getMonth(), d.getDate(), d.getHours(), d.getMinutes(), d.getSeconds(), d.getMilliseconds());
  return (loc - base) / 86400000;
}

export function isMidnight(d: Date): boolean {
  return d.getHours() === 0 && d.getMinutes() === 0 && d.getSeconds() === 0 && d.getMilliseconds() === 0;
}

function tzOffsetStr(d: Date, full: boolean): string {
  const off = -d.getTimezoneOffset();
  const sign = off < 0 ? '-' : '+';
  const a = Math.abs(off);
  return sign + (full ? pad(Math.floor(a / 60)) + ':' + pad(a % 60) : String(Math.floor(a / 60)));
}

/** Format personnalisé .NET (yyyy-MM-dd HH:mm:ss, dddd d MMMM…). */
export function formatDateCustom(d: Date, f: string, cul: Culture): string {
  let out = '';
  const n = f.length;
  for (let i = 0; i < n; ) {
    const c = f[i];
    let j = i;
    switch (c) {
      case 'd': {
        while (j < n && f[j] === 'd') j++;
        const k = j - i;
        out += k === 1 ? d.getDate() : k === 2 ? pad(d.getDate()) : k === 3 ? cul.daysShort[d.getDay()] : cul.days[d.getDay()];
        break;
      }
      case 'M': {
        while (j < n && f[j] === 'M') j++;
        const k = j - i;
        out += k === 1 ? d.getMonth() + 1 : k === 2 ? pad(d.getMonth() + 1) : k === 3 ? cul.monthsShort[d.getMonth()] : cul.months[d.getMonth()];
        break;
      }
      case 'y': {
        while (j < n && f[j] === 'y') j++;
        const k = j - i;
        const y = d.getFullYear();
        out += k === 1 ? y % 100 : k === 2 ? pad(y % 100) : pad(y, k);
        break;
      }
      case 'H': {
        while (j < n && f[j] === 'H') j++;
        out += j - i === 1 ? d.getHours() : pad(d.getHours());
        break;
      }
      case 'h': {
        while (j < n && f[j] === 'h') j++;
        const h = d.getHours() % 12 || 12;
        out += j - i === 1 ? h : pad(h);
        break;
      }
      case 'm': {
        while (j < n && f[j] === 'm') j++;
        out += j - i === 1 ? d.getMinutes() : pad(d.getMinutes());
        break;
      }
      case 's': {
        while (j < n && f[j] === 's') j++;
        out += j - i === 1 ? d.getSeconds() : pad(d.getSeconds());
        break;
      }
      case 'f':
      case 'F': {
        while (j < n && f[j] === c) j++;
        const k = Math.min(j - i, 7);
        let frac = pad(d.getMilliseconds(), 3).padEnd(k, '0').slice(0, k);
        if (c === 'F') frac = frac.replace(/0+$/, '');
        out += frac;
        break;
      }
      case 't': {
        while (j < n && f[j] === 't') j++;
        const ap = d.getHours() < 12 ? cul.am : cul.pm;
        out += j - i === 1 ? ap.slice(0, 1) : ap;
        break;
      }
      case 'z': {
        while (j < n && f[j] === 'z') j++;
        const k = j - i;
        out += k === 1 ? tzOffsetStr(d, false) : k === 2 ? tzOffsetStr(d, false).replace(/^([+-])(\d)$/, '$10$2') : tzOffsetStr(d, true);
        break;
      }
      case 'K':
        out += tzOffsetStr(d, true);
        j = i + 1;
        break;
      case 'g': {
        while (j < n && f[j] === 'g') j++;
        out += 'A.D.';
        break;
      }
      case ':':
        out += cul.timeSep;
        j = i + 1;
        break;
      case '/':
        out += cul.dateSep;
        j = i + 1;
        break;
      case '"':
      case "'": {
        j = i + 1;
        while (j < n && f[j] !== c) out += f[j++];
        j++;
        break;
      }
      case '\\':
        out += f[i + 1] ?? '';
        j = i + 2;
        break;
      case '%':
        if (i + 1 < n) out += formatDateCustom(d, f[i + 1], cul);
        j = i + 2;
        break;
      default:
        out += c;
        j = i + 1;
    }
    i = j;
  }
  return out;
}

const STD_DATE = new Set(['d', 'D', 'f', 'F', 'g', 'G', 'm', 'M', 'o', 'O', 'r', 'R', 's', 't', 'T', 'u', 'U', 'y', 'Y']);

export function isStandardDateFormat(f: string): boolean {
  return f.length === 1 && STD_DATE.has(f);
}

export function formatDateStandard(d: Date, f: string, cul: Culture): string {
  switch (f) {
    case 'd': return formatDateCustom(d, cul.shortDate, cul);
    case 'D': return formatDateCustom(d, cul.longDate, cul);
    case 'f': return formatDateCustom(d, cul.longDate + ' ' + cul.shortTime, cul);
    case 'F': return formatDateCustom(d, cul.longDate + ' ' + cul.longTime, cul);
    case 'g': return formatDateCustom(d, cul.shortDate + ' ' + cul.shortTime, cul);
    case 'G': return formatDateCustom(d, cul.shortDate + ' ' + cul.longTime, cul);
    case 'm':
    case 'M': return formatDateCustom(d, cul.name.startsWith('en') ? (cul.name === 'en-US' ? 'MMMM d' : 'd MMMM') : 'd MMMM', cul);
    case 't': return formatDateCustom(d, cul.shortTime, cul);
    case 'T': return formatDateCustom(d, cul.longTime, cul);
    case 's': return formatDateCustom(d, "yyyy'-'MM'-'dd'T'HH':'mm':'ss", getCulture('en-US'));
    case 'u': return formatDateCustom(d, "yyyy'-'MM'-'dd HH':'mm':'ss'Z'", getCulture('en-US'));
    case 'o':
    case 'O': return formatDateCustom(d, "yyyy'-'MM'-'dd'T'HH':'mm':'ss'.'fffffff", getCulture('en-US'));
    case 'r':
    case 'R': return formatDateCustom(d, "ddd, dd MMM yyyy HH':'mm':'ss 'GMT'", getCulture('en-US'));
    case 'y':
    case 'Y': return formatDateCustom(d, 'MMMM yyyy', cul);
    case 'U': return formatDateCustom(d, cul.longDate + ' ' + cul.longTime, cul);
    default: return formatDateCustom(d, f, cul);
  }
}

/** Date -> texte « CStr » : date courte si minuit, sinon format G. */
export function dateToStr(d: Date, cul: Culture): string {
  return formatDateStandard(d, isMidnight(d) ? 'd' : 'G', cul);
}

// ---------------------------------------------------------------- DateAdd / DateDiff / DatePart

function addMonths(d: Date, n: number): Date {
  const r = new Date(d.getTime());
  const day = r.getDate();
  r.setDate(1);
  r.setMonth(r.getMonth() + n);
  r.setDate(Math.min(day, daysInMonth(r.getFullYear(), r.getMonth())));
  return r;
}

export function dateAdd(interval: string, n: number, d: Date): Date {
  n = Math.round(n);
  switch (interval.toLowerCase()) {
    case 'yyyy': return addMonths(d, n * 12);
    case 'q': return addMonths(d, n * 3);
    case 'm': return addMonths(d, n);
    case 'y':
    case 'd':
    case 'w': { const r = new Date(d.getTime()); r.setDate(r.getDate() + n); return r; }
    case 'ww': { const r = new Date(d.getTime()); r.setDate(r.getDate() + 7 * n); return r; }
    case 'h': { const r = new Date(d.getTime()); r.setHours(r.getHours() + n); return r; }
    case 'n': { const r = new Date(d.getTime()); r.setMinutes(r.getMinutes() + n); return r; }
    case 's': { const r = new Date(d.getTime()); r.setSeconds(r.getSeconds() + n); return r; }
    default: throw new Error(`Intervalle de date invalide : "${interval}"`);
  }
}

function wallMs(d: Date): number {
  return Date.UTC(d.getFullYear(), d.getMonth(), d.getDate(), d.getHours(), d.getMinutes(), d.getSeconds(), d.getMilliseconds());
}

function dayNumber(d: Date): number {
  return Math.floor(Date.UTC(d.getFullYear(), d.getMonth(), d.getDate()) / 86400000);
}

export function dateDiff(interval: string, a: Date, b: Date, firstDay = 0): number {
  switch (interval.toLowerCase()) {
    case 'yyyy': return b.getFullYear() - a.getFullYear();
    case 'q': return (b.getFullYear() * 4 + Math.floor(b.getMonth() / 3)) - (a.getFullYear() * 4 + Math.floor(a.getMonth() / 3));
    case 'm': return (b.getFullYear() * 12 + b.getMonth()) - (a.getFullYear() * 12 + a.getMonth());
    case 'y':
    case 'd': return dayNumber(b) - dayNumber(a);
    case 'w': return Math.trunc((dayNumber(b) - dayNumber(a)) / 7);
    case 'ww': {
      const wa = Math.floor((dayNumber(a) + 4 - firstDay) / 7);
      const wb = Math.floor((dayNumber(b) + 4 - firstDay) / 7);
      return wb - wa;
    }
    case 'h': return Math.floor(wallMs(b) / 3600000) - Math.floor(wallMs(a) / 3600000);
    case 'n': return Math.floor(wallMs(b) / 60000) - Math.floor(wallMs(a) / 60000);
    case 's': return Math.floor(wallMs(b) / 1000) - Math.floor(wallMs(a) / 1000);
    default: throw new Error(`Intervalle de date invalide : "${interval}"`);
  }
}

/** Jour de la semaine VB : 1 = dimanche (ou selon firstDay VB 1..7). */
export function vbWeekday(d: Date, firstDow = 1): number {
  const w = d.getDay() + 1; // 1..7, dimanche=1
  const fd = firstDow === 0 ? 1 : firstDow;
  return ((w - fd + 7) % 7) + 1;
}

export function dayOfYear(d: Date): number {
  return Math.round((Date.UTC(d.getFullYear(), d.getMonth(), d.getDate()) - Date.UTC(d.getFullYear(), 0, 1)) / 86400000) + 1;
}

export function datePart(interval: string, d: Date, firstDow = 1): number {
  switch (interval.toLowerCase()) {
    case 'yyyy': return d.getFullYear();
    case 'q': return Math.floor(d.getMonth() / 3) + 1;
    case 'm': return d.getMonth() + 1;
    case 'y': return dayOfYear(d);
    case 'd': return d.getDate();
    case 'w': return vbWeekday(d, firstDow);
    case 'ww': {
      const jan1 = mkDate(d.getFullYear(), 0, 1);
      const offset = vbWeekday(jan1, firstDow) - 1;
      return Math.floor((dayOfYear(d) - 1 + offset) / 7) + 1;
    }
    case 'h': return d.getHours();
    case 'n': return d.getMinutes();
    case 's': return d.getSeconds();
    default: throw new Error(`Intervalle de date invalide : "${interval}"`);
  }
}
