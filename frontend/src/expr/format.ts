// Mise en forme : formats .NET standard (N2, C, P, d…) et masques personnalisés (#,##0.00;(#,##0.00)),
// formats nommés VB (Currency, Fixed, Short Date…).

import type { Culture } from './culture.ts';
import { getCulture } from './culture.ts';
import { formatDateCustom, formatDateStandard, isStandardDateFormat, parseDateStr } from './dates.ts';
import { groupDigits, numToStr, parseNumber, toFixedDec } from './num.ts';
import { toStr } from './values.ts';

export type FormatInput = string | number | boolean | Date | null | undefined | Uint8Array;

// ------------------------------------------------------------------ formats numériques standard

function signed(neg: boolean, s: string): string {
  return neg ? '-' + s : s;
}

function formatCurrency(abs: number, neg: boolean, digits: number, cul: Culture): string {
  const body = withGroup(toFixedDec(abs, digits), cul, cul.grp);
  const isZero = !/[1-9]/.test(body);
  if (isZero) neg = false;
  if (cul.curAfter) return signed(neg, body + ' ' + cul.cur);
  return signed(neg, cul.cur + body);
}

function withGroup(fixed: string, cul: Culture, grp: string): string {
  const dot = fixed.indexOf('.');
  const ip = dot < 0 ? fixed : fixed.slice(0, dot);
  const fp = dot < 0 ? '' : fixed.slice(dot + 1);
  return groupDigits(ip, grp) + (fp ? cul.dec + fp : '');
}

function expFormat(abs: number, digits: number, upper: boolean, expDigits: number, cul: Culture): string {
  const ex = abs.toExponential(digits);
  const m = /^([\d.]+)e([+-])(\d+)$/.exec(ex)!;
  const mant = cul.dec !== '.' ? m[1].replace('.', cul.dec) : m[1];
  return mant + (upper ? 'E' : 'e') + m[2] + m[3].padStart(expDigits, '0');
}

/** Formats numériques standard : retourne null si `f` n'en est pas un. */
export function formatNumberStandard(n: number, f: string, cul: Culture): string | null {
  const m = /^([a-zA-Z])(\d{0,2})$/.exec(f);
  if (!m) return null;
  const spec = m[1];
  const prec = m[2] === '' ? -1 : parseInt(m[2], 10);
  if (!Number.isFinite(n)) return numToStr(n, cul);
  const neg = n < 0;
  const abs = Math.abs(n);
  switch (spec) {
    case 'N':
    case 'n': {
      const d = prec < 0 ? 2 : prec;
      const body = withGroup(toFixedDec(abs, d), cul, cul.grp);
      return signed(neg && /[1-9]/.test(body), body);
    }
    case 'F':
    case 'f': {
      const d = prec < 0 ? 2 : prec;
      const body = toFixedDec(abs, d);
      return signed(neg && /[1-9]/.test(body), cul.dec !== '.' ? body.replace('.', cul.dec) : body);
    }
    case 'C':
    case 'c': return formatCurrency(abs, neg, prec < 0 ? 2 : prec, cul);
    case 'P':
    case 'p': {
      const d = prec < 0 ? 2 : prec;
      const body = withGroup(toFixedDec(abs * 100, d), cul, cul.grp);
      const out = body + (cul.pctSpace ? ' %' : '%');
      return signed(neg && /[1-9]/.test(body), out);
    }
    case 'D':
    case 'd': {
      if (!Number.isInteger(n)) return null;
      const body = String(abs).padStart(prec < 0 ? 1 : prec, '0');
      return signed(neg, body);
    }
    case 'E':
    case 'e': return signed(neg, expFormat(abs, prec < 0 ? 6 : prec, spec === 'E', 3, cul));
    case 'G':
    case 'g': {
      if (prec <= 0) return numToStr(n, cul);
      const s = String(Number(abs.toPrecision(prec)));
      const out = /e/.test(s) ? expFormat(abs, prec - 1, spec === 'G', 2, cul) : cul.dec !== '.' ? s.replace('.', cul.dec) : s;
      return signed(neg, out);
    }
    case 'R':
    case 'r': return numToStr(n, cul);
    case 'X':
    case 'x': {
      if (!Number.isInteger(n)) return null;
      let h = (n < 0 ? n + 4294967296 : n).toString(16);
      if (prec > 0) h = h.padStart(prec, '0');
      return spec === 'X' ? h.toUpperCase() : h;
    }
    default: return null;
  }
}

// ------------------------------------------------------------------ masques numériques personnalisés

interface Piece {
  t: 'lit' | 'dig' | 'dot' | 'grp' | 'exp';
  c: string;
}

function splitSections(f: string): string[] {
  const out: string[] = [];
  let cur = '';
  for (let i = 0; i < f.length; i++) {
    const c = f[i];
    if (c === '\\') { cur += c + (f[++i] ?? ''); continue; }
    if (c === "'" || c === '"') {
      const j = f.indexOf(c, i + 1);
      const end = j < 0 ? f.length : j;
      cur += f.slice(i, end + 1);
      i = end;
      continue;
    }
    if (c === ';') { out.push(cur); cur = ''; continue; }
    cur += c;
  }
  out.push(cur);
  return out;
}

function parseMask(sec: string): { pieces: Piece[]; pct: number; permille: number } {
  const pieces: Piece[] = [];
  let pct = 0, permille = 0;
  for (let i = 0; i < sec.length; i++) {
    const c = sec[i];
    if (c === '\\') { pieces.push({ t: 'lit', c: sec[++i] ?? '' }); continue; }
    if (c === "'" || c === '"') {
      const j = sec.indexOf(c, i + 1);
      const end = j < 0 ? sec.length : j;
      pieces.push({ t: 'lit', c: sec.slice(i + 1, end) });
      i = end;
      continue;
    }
    if (c === '0' || c === '#') pieces.push({ t: 'dig', c });
    else if (c === '.') pieces.push({ t: 'dot', c });
    else if (c === ',') pieces.push({ t: 'grp', c });
    else if (c === '%') { pct++; pieces.push({ t: 'lit', c: '%' }); }
    else if (c === '‰') { permille++; pieces.push({ t: 'lit', c }); }
    else if ((c === 'E' || c === 'e') && /^[+-]?0/.test(sec.slice(i + 1))) {
      const m = /^[Ee]([+-]?)(0+)/.exec(sec.slice(i))!;
      pieces.push({ t: 'exp', c: m[1] + m[2] });
      i += m[0].length - 1;
    } else pieces.push({ t: 'lit', c });
  }
  return { pieces, pct, permille };
}

function applyMask(abs: number, neg: boolean, sec: string, cul: Culture, showSign: boolean): string {
  const { pieces, pct, permille } = parseMask(sec);
  let v = abs;
  if (pct) v *= Math.pow(100, pct);
  if (permille) v *= Math.pow(1000, permille);

  // positions
  const digIdx: number[] = [];
  let dotAt = -1;
  pieces.forEach((p, i) => {
    if (p.t === 'dig') digIdx.push(i);
    else if (p.t === 'dot' && dotAt < 0 && digIdx.length >= 0) dotAt = i;
  });
  const expAt = pieces.findIndex((p) => p.t === 'exp');
  const firstDig = digIdx.length ? digIdx[0] : -1;
  // virgules : séparateurs de milliers (entre chiffres) ou mise à l'échelle (après le dernier chiffre entier)
  let grouping = false;
  let scale = 0;
  const intEnd = dotAt >= 0 ? dotAt : expAt >= 0 ? expAt : pieces.length;
  const lastIntDig = digIdx.filter((i) => i < intEnd).pop() ?? -1;
  pieces.forEach((p, i) => {
    if (p.t !== 'grp') return;
    if (firstDig >= 0 && i > firstDig && i < lastIntDig) grouping = true;
    else if (lastIntDig >= 0 && i > lastIntDig && i < intEnd) scale++;
  });
  v = v / Math.pow(1000, scale);

  const fracDig = digIdx.filter((i) => dotAt >= 0 && i > dotAt && (expAt < 0 || i < expAt));
  const maxDec = fracDig.length;
  let minDec = 0;
  fracDig.forEach((i, k) => { if (pieces[i].c === '0') minDec = k + 1; });
  const intDig = digIdx.filter((i) => i < intEnd);

  let exponentStr = '';
  if (expAt >= 0) {
    const ep = pieces[expAt].c;
    const expDigits = ep.replace(/^[+-]/, '').length;
    const sign = ep[0] === '+' || ep[0] === '-' ? ep[0] : '-';
    let e = 0;
    if (v !== 0) {
      const wantInt = Math.max(1, intDig.length);
      e = Math.floor(Math.log10(v)) - (wantInt - 1);
      v = v / Math.pow(10, e);
      if (Number(toFixedDec(v, maxDec)) >= Math.pow(10, wantInt)) { v /= 10; e += 1; }
    }
    const ae = Math.abs(e);
    exponentStr = 'E' + (e < 0 ? '-' : sign === '+' ? '+' : '') + String(ae).padStart(expDigits, '0');
  }

  const fixed = toFixedDec(v, maxDec);
  const dotPos = fixed.indexOf('.');
  let intStr = dotPos < 0 ? fixed : fixed.slice(0, dotPos);
  let fracStr = dotPos < 0 ? '' : fixed.slice(dotPos + 1);
  // retirer les zéros de fin non exigés
  while (fracStr.length > minDec && fracStr.endsWith('0')) fracStr = fracStr.slice(0, -1);
  const minInt = intDig.filter((i) => pieces[i].c === '0').length;
  if (intStr === '0') intStr = '';
  if (intStr.length < minInt) intStr = intStr.padStart(minInt, '0');
  const allZero = !/[1-9]/.test(intStr + fracStr);

  // remplissage des chiffres entiers de droite à gauche
  const outInt: Record<number, string> = {};
  if (intDig.length) {
    let rest = intStr;
    for (let k = intDig.length - 1; k >= 0; k--) {
      const idx = intDig[k];
      if (k === 0) { outInt[idx] = rest; rest = ''; }
      else {
        const ch = rest.length ? rest[rest.length - 1] : '';
        rest = rest.slice(0, -1);
        outInt[idx] = ch;
      }
    }
    if (grouping && !(intDig.length > 1 && pieces.slice(firstDig, lastIntDig + 1).some((p) => p.t === 'lit'))) {
      const all = intDig.map((i) => outInt[i]).join('');
      const g = groupDigits(all, cul.grp);
      intDig.forEach((i, k) => { outInt[i] = k === 0 ? g : ''; });
    }
  }
  let fk = 0;
  const outFrac: Record<number, string> = {};
  fracDig.forEach((i) => { outFrac[i] = fracStr[fk++] ?? ''; });

  let out = '';
  for (let i = 0; i < pieces.length; i++) {
    const p = pieces[i];
    if (p.t === 'lit') out += p.c;
    else if (p.t === 'dig') out += i in outInt ? outInt[i] : outFrac[i] ?? '';
    else if (p.t === 'dot') {
      // la virgule décimale n'apparaît que s'il y a une fraction
      if (fracStr.length > 0 || minDec > 0) out += cul.dec;
    } else if (p.t === 'exp') out += exponentStr;
  }
  if (neg && showSign && !allZero) out = '-' + out;
  return out;
}

/** Applique un masque personnalisé .NET à un nombre. */
export function formatNumberCustom(n: number, f: string, cul: Culture): string {
  if (!Number.isFinite(n)) return numToStr(n, cul);
  const secs = splitSections(f);
  const neg = n < 0;
  let sec: string;
  let showSign = true;
  if (secs.length === 1) sec = secs[0];
  else if (secs.length === 2) {
    if (neg) { sec = secs[1]; showSign = false; } else sec = secs[0];
  } else {
    if (n === 0) sec = secs[2];
    else if (neg) { sec = secs[1]; showSign = false; }
    else sec = secs[0];
  }
  return applyMask(Math.abs(n), neg, sec, cul, showSign);
}

// ------------------------------------------------------------------ formats nommés VB

const NAMED: Record<string, string> = {
  'general number': 'gn', currency: 'cur', fixed: 'fix', standard: 'std', percent: 'pct', scientific: 'sci',
  'yes/no': 'yn', 'true/false': 'tf', 'on/off': 'oo',
  'general date': 'gd', 'long date': 'ld', 'medium date': 'md', 'short date': 'sd', 'long time': 'lt', 'medium time': 'mt', 'short time': 'st',
};

function vbNamed(v: FormatInput, name: string, cul: Culture): string | null {
  const key = NAMED[name.toLowerCase()];
  if (!key) return null;
  if (v instanceof Date) {
    switch (key) {
      case 'gd': return formatDateStandard(v, v.getHours() + v.getMinutes() + v.getSeconds() === 0 ? 'd' : 'G', cul);
      case 'ld': return formatDateStandard(v, 'D', cul);
      case 'md': return formatDateCustom(v, 'dd-MMM-yy', cul);
      case 'sd': return formatDateStandard(v, 'd', cul);
      case 'lt': return formatDateStandard(v, 'T', cul);
      case 'mt': return formatDateCustom(v, 'hh:mm tt', cul);
      case 'st': return formatDateCustom(v, 'HH:mm', cul);
      default: return null;
    }
  }
  const n = typeof v === 'number' ? v : typeof v === 'boolean' ? (v ? -1 : 0) : typeof v === 'string' ? parseNumber(v, cul) : null;
  if (n === null || n === undefined) return null;
  switch (key) {
    case 'gn': return numToStr(n, cul);
    case 'cur': return formatNumberStandard(n, 'C', cul);
    case 'fix': return formatNumberStandard(n, 'F2', cul);
    case 'std': return formatNumberStandard(n, 'N2', cul);
    case 'pct': return formatNumberStandard(n, 'P0', cul)?.replace(/ %/, '%') ?? null;
    case 'sci': return expFormat(Math.abs(n), 2, true, 2, cul).replace(/^/, n < 0 ? '-' : '');
    case 'yn': return n === 0 ? 'No' : 'Yes';
    case 'tf': return n === 0 ? 'False' : 'True';
    case 'oo': return n === 0 ? 'Off' : 'On';
    default: return null;
  }
}

// ------------------------------------------------------------------ point d'entrée

const DATE_LETTERS = /[yMdHhmsft]/;

function looksLikeDateMask(f: string): boolean {
  // retire littéraux entre quotes
  const t = f.replace(/'[^']*'|"[^"]*"|\\./g, '');
  return DATE_LETTERS.test(t) && !/[0#]/.test(t);
}

/** Met en forme une valeur avec un format .NET / VB (null/vide -> ToString). */
export function formatValue(v: FormatInput, format: string | null | undefined, culture?: string): string {
  return formatWith(v, format, getCulture(culture));
}

export function formatWith(v: FormatInput, format: string | null | undefined, cul: Culture): string {
  if (v === null || v === undefined) return '';
  if (format === null || format === undefined || format === '') return toStr(v, cul);
  const f = format;
  if (v instanceof Date) {
    const named = vbNamed(v, f, cul);
    if (named !== null) return named;
    if (isStandardDateFormat(f)) return formatDateStandard(v, f, cul);
    return formatDateCustom(v, f.length === 2 && f[0] === '%' ? f : f, cul);
  }
  if (typeof v === 'boolean') {
    const named = vbNamed(v, f, cul);
    if (named !== null) return named;
    return toStr(v, cul);
  }
  if (typeof v === 'string') {
    const named = vbNamed(v, f, cul);
    if (named !== null) return named;
    const n = v.trim() === '' ? null : parseNumber(v, cul);
    if (n !== null && !looksLikeDateMask(f)) return formatNumber(n, f, cul);
    if (looksLikeDateMask(f) || isStandardDateFormat(f)) {
      const d = parseDateStr(v, cul);
      if (d) return isStandardDateFormat(f) ? formatDateStandard(d, f, cul) : formatDateCustom(d, f, cul);
    }
    if (f === '>') return v.toUpperCase();
    if (f === '<') return v.toLowerCase();
    return v;
  }
  if (typeof v === 'number') {
    const named = vbNamed(v, f, cul);
    if (named !== null) return named;
    return formatNumber(v, f, cul);
  }
  return toStr(v, cul);
}

function formatNumber(n: number, f: string, cul: Culture): string {
  const std = formatNumberStandard(n, f, cul);
  if (std !== null) return std;
  return formatNumberCustom(n, f, cul);
}
