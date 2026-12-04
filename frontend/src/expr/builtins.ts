// Bibliothèque de fonctions intégrées (VB, Math, Convert, String, DateTime, agrégats RDL, Lookup).
// Importer ce module enregistre les fonctions dans REGISTRY.

import { CONSTS, aliasFn, defFn, defLazy } from './env.ts';
import type { Env } from './env.ts';
import { currentIndex, ciGet, evalNode, rowsForScope, scopeKnown, withRowOnly } from './interp.ts';
import { dateAdd, dateDiff, datePart, formatDateStandard, mkDate, vbWeekday, daysInMonth } from './dates.ts';
import { formatComposite } from './methods.ts';
import { formatNumberStandard, formatWith } from './format.ts';
import type { FormatInput } from './format.ts';
import { awayRound, bankersRound, numToStr, parseNumber, valParse } from './num.ts';
import type { Node } from './parser.ts';
import { getCulture } from './culture.ts';
import {
  VbError, compareValues, isDateValue, isNumericValue, toBool, toDate, toInt, toNum, toStr, typeName, valuesEqual,
} from './values.ts';

type Row = Record<string, unknown>;

const S = (v: unknown, env: Env): string => toStr(v, env.cul);
const N = (v: unknown, env: Env): number => toNum(v, env.cul);
const isNil = (v: unknown): boolean => v === null || v === undefined;

// ------------------------------------------------------------------ constantes

const C = (k: string, v: unknown): void => { CONSTS.set(k, v); };
C('vbcrlf', '\r\n'); C('vbnewline', '\r\n'); C('vbcr', '\r'); C('vblf', '\n'); C('vbtab', '\t'); C('vbnullstring', '');
C('vbnullchar', '\0'); C('vbback', '\b'); C('vbformfeed', '\f'); C('vbverticaltab', '\v');
C('vbtrue', -1); C('vbfalse', 0);
['sunday', 'monday', 'tuesday', 'wednesday', 'thursday', 'friday', 'saturday'].forEach((d, i) => { C('vb' + d, i + 1); C('dayofweek.' + d, i); });
C('vbusesystemdayofweek', 0); C('vbfirstjan1', 1); C('vbfirstfourdays', 2); C('vbfirstfullweek', 3); C('vbusesystem', 0);
C('vbgeneraldate', 0); C('vblongdate', 1); C('vbshortdate', 2); C('vblongtime', 3); C('vbshorttime', 4);
C('vbuppercase', 1); C('vblowercase', 2); C('vbproperCase'.toLowerCase(), 3);
C('vbbinarycompare', 0); C('vbtextcompare', 1); C('comparemethod.binary', 0); C('comparemethod.text', 1);
C('environment.newline', '\r\n'); C('math.pi', Math.PI); C('math.e', Math.E); C('string.empty', '');
C('double.maxvalue', Number.MAX_VALUE); C('double.minvalue', -Number.MAX_VALUE); C('double.epsilon', Number.MIN_VALUE);
C('int32.maxvalue', 2147483647); C('int32.minvalue', -2147483648); C('integer.maxvalue', 2147483647); C('integer.minvalue', -2147483648);
C('int64.maxvalue', 9223372036854775807); C('int64.minvalue', -9223372036854775808); C('long.maxvalue', 9223372036854775807);
C('decimal.maxvalue', 7.9228162514264338e28); C('decimal.minvalue', -7.9228162514264338e28); C('decimal.zero', 0); C('decimal.one', 1);
C('datetime.minvalue', mkDate(1, 0, 1)); C('date.minvalue', mkDate(1, 0, 1)); C('datetime.maxvalue', mkDate(9999, 11, 31, 23, 59, 59));
C('midpointrounding.toeven', 0); C('midpointrounding.awayfromzero', 1);
C('stringcomparison.currentculture', 0); C('stringcomparison.currentcultureignorecase', 1); C('stringcomparison.invariantculture', 2);
C('stringcomparison.invariantcultureignorecase', 3); C('stringcomparison.ordinal', 4); C('stringcomparison.ordinalignorecase', 5);
C('stringsplitoptions.none', 0); C('stringsplitoptions.removeemptyentries', 1);
C('dbnull.value', null);
C('cultureinfo.invariantculture', { __culture: 'en-US' }); C('cultureinfo.currentculture', null);
C('globalization.cultureinfo.invariantculture', { __culture: 'en-US' });

// ------------------------------------------------------------------ texte

const CP1252 = '€\u0081‚ƒ„…†‡ˆ‰Š‹Œ\u008dŽ\u008f\u0090‘’“”•–—˜™š›œ\u009džŸ';

function chr(n: number): string {
  if (n < 0 || n > 65535) throw new VbError("L'argument « CharCode » est hors limites pour Chr");
  if (n >= 128 && n <= 159) return CP1252[n - 128];
  return String.fromCharCode(n);
}

function asc(s: string): number {
  if (s === '') throw new VbError("L'argument « String » pour Asc ne peut pas être vide.");
  const i = CP1252.indexOf(s[0]);
  return i >= 0 ? 128 + i : s.charCodeAt(0);
}

const VB_TRIM_L = /^[ 　]+/;
const VB_TRIM_R = /[ 　]+$/;

defFn('Left', 2, 2, (a, env) => {
  const n = N(a[1], env);
  if (n < 0) throw new VbError("L'argument « Length » doit être supérieur ou égal à zéro.");
  return S(a[0], env).slice(0, n);
});
defFn('Right', 2, 2, (a, env) => {
  const s = S(a[0], env);
  const n = N(a[1], env);
  if (n < 0) throw new VbError("L'argument « Length » doit être supérieur ou égal à zéro.");
  return n >= s.length ? s : s.slice(s.length - n);
});
defFn('Mid', 2, 3, (a, env) => {
  const s = S(a[0], env);
  const st = N(a[1], env);
  if (st < 1) throw new VbError("L'argument « Start » doit être supérieur à zéro.");
  if (st > s.length) return '';
  if (a.length < 3 || isNil(a[2])) return s.slice(st - 1);
  const len = N(a[2], env);
  if (len < 0) throw new VbError("L'argument « Length » doit être supérieur ou égal à zéro.");
  return s.substr(st - 1, len);
});
defFn('Len', 1, 1, (a, env) => (isNil(a[0]) ? 0 : S(a[0], env).length));
defFn('Trim', 1, 1, (a, env) => S(a[0], env).replace(VB_TRIM_L, '').replace(VB_TRIM_R, ''));
defFn('LTrim', 1, 1, (a, env) => S(a[0], env).replace(VB_TRIM_L, ''));
defFn('RTrim', 1, 1, (a, env) => S(a[0], env).replace(VB_TRIM_R, ''));
defFn('UCase', 1, 1, (a, env) => S(a[0], env).toUpperCase());
defFn('LCase', 1, 1, (a, env) => S(a[0], env).toLowerCase());
defFn('Replace', 3, 6, (a, env) => {
  const s = S(a[0], env);
  const f = S(a[1], env);
  const r = S(a[2], env);
  const start = a.length > 3 && !isNil(a[3]) ? N(a[3], env) : 1;
  const count = a.length > 4 && !isNil(a[4]) ? N(a[4], env) : -1;
  const ci = a.length > 5 && N(a[5], env) === 1;
  const sub = start > 1 ? s.slice(start - 1) : s;
  if (f === '') return sub;
  let out = '';
  let i = 0;
  let n = 0;
  const hay = ci ? sub.toLowerCase() : sub;
  const needle = ci ? f.toLowerCase() : f;
  for (;;) {
    const j = count >= 0 && n >= count ? -1 : hay.indexOf(needle, i);
    if (j < 0) { out += sub.slice(i); break; }
    out += sub.slice(i, j) + r;
    i = j + f.length;
    n++;
  }
  return out;
});
defFn('InStr', 2, 4, (a, env) => {
  let start = 1, s1: string, s2: string, ci = false;
  if (a.length >= 3) {
    start = N(a[0], env);
    s1 = S(a[1], env);
    s2 = S(a[2], env);
    ci = a.length > 3 && N(a[3], env) === 1;
  } else {
    s1 = S(a[0], env);
    s2 = S(a[1], env);
  }
  if (start < 1) throw new VbError("L'argument « Start » doit être supérieur à zéro.");
  if (s1 === '') return 0;
  if (s2 === '') return start;
  if (ci) { s1 = s1.toLowerCase(); s2 = s2.toLowerCase(); }
  return s1.indexOf(s2, start - 1) + 1;
});
defFn('InStrRev', 2, 4, (a, env) => {
  let s1 = S(a[0], env), s2 = S(a[1], env);
  const start = a.length > 2 && !isNil(a[2]) && N(a[2], env) !== -1 ? N(a[2], env) : s1.length;
  if (a.length > 3 && N(a[3], env) === 1) { s1 = s1.toLowerCase(); s2 = s2.toLowerCase(); }
  if (s2 === '') return start;
  return s1.lastIndexOf(s2, start - s2.length) + 1;
});
defFn('Split', 1, 4, (a, env) => {
  const s = isNil(a[0]) ? '' : S(a[0], env);
  const d = a.length > 1 && !isNil(a[1]) ? S(a[1], env) : ' ';
  const limit = a.length > 2 && !isNil(a[2]) ? N(a[2], env) : -1;
  const ci = a.length > 3 && N(a[3], env) === 1;
  if (s === '') return [];
  if (d === '') return [s];
  let parts: string[];
  if (ci) parts = s.split(new RegExp(d.replace(/[.*+?^${}()|[\]\\]/g, '\\$&'), 'i'));
  else parts = s.split(d);
  if (limit > 0 && parts.length > limit) {
    const head = parts.slice(0, limit - 1);
    const rest = s.split(d).slice(limit - 1).join(d);
    parts = [...head, rest];
  }
  return parts;
});
defFn('Join', 1, 2, (a, env) => {
  const arr = a[0];
  const d = a.length > 1 && !isNil(a[1]) ? S(a[1], env) : ' ';
  if (Array.isArray(arr)) return arr.map((x) => S(x, env)).join(d);
  if (isNil(arr)) return '';
  throw new VbError('Join : un tableau est attendu');
});
defFn('StrDup', 2, 2, (a, env) => {
  const n = N(a[0], env);
  if (n < 0) throw new VbError("L'argument « Number » doit être supérieur ou égal à zéro.");
  const c = typeof a[1] === 'number' ? chr(a[1]) : S(a[1], env)[0] ?? '';
  return c.repeat(n);
});
defFn('String', 2, 2, (a, env) => {
  const c = typeof a[1] === 'number' ? chr(a[1]) : S(a[1], env)[0] ?? '';
  return c.repeat(Math.max(0, N(a[0], env)));
});
defFn('Space', 1, 1, (a, env) => ' '.repeat(Math.max(0, N(a[0], env))));
defFn('StrReverse', 1, 1, (a, env) => [...S(a[0], env)].reverse().join(''));
defFn('StrComp', 2, 3, (a, env) => {
  let x = S(a[0], env), y = S(a[1], env);
  if (a.length > 2 && N(a[2], env) === 1) { x = x.toLowerCase(); y = y.toLowerCase(); }
  return x < y ? -1 : x > y ? 1 : 0;
});
defFn('StrConv', 2, 3, (a, env) => {
  const s = S(a[0], env);
  const m = N(a[1], env);
  if (m === 1) return s.toUpperCase();
  if (m === 2) return s.toLowerCase();
  if (m === 3) return s.toLowerCase().replace(/(^|[\s\-_.,;:!?()[\]{}'"/\\])(\p{L})/gu, (_x, p: string, c: string) => p + c.toUpperCase());
  return s;
});
defFn('Chr', 1, 1, (a, env) => chr(N(a[0], env)));
defFn('ChrW', 1, 1, (a, env) => String.fromCodePoint(N(a[0], env)));
defFn('Asc', 1, 1, (a, env) => asc(S(a[0], env)));
defFn('AscW', 1, 1, (a, env) => S(a[0], env).codePointAt(0) ?? 0);
defFn('Hex', 1, 1, (a, env) => { const n = toInt(a[0], env.cul); return (n < 0 ? n + 4294967296 : n).toString(16).toUpperCase(); });
defFn('Oct', 1, 1, (a, env) => { const n = toInt(a[0], env.cul); return (n < 0 ? n + 4294967296 : n).toString(8); });
defFn('Str', 1, 1, (a, env) => { const n = N(a[0], env); return (n >= 0 ? ' ' : '') + numToStr(n); });
defFn('Val', 1, 1, (a, env) => (typeof a[0] === 'number' ? a[0] : valParse(S(a[0], env))));
defFn('GetChar', 2, 2, (a, env) => {
  const str = S(a[0], env);
  const i = N(a[1], env);
  if (i < 1 || i > str.length) throw new VbError("L'argument « Index » est hors limites pour GetChar.");
  return str[i - 1];
});
defFn('Space$', 1, 1, (a, env) => ' '.repeat(Math.max(0, N(a[0], env))));
defFn('Format', 1, 4, (a, env) => (a.length < 2 || isNil(a[1]) ? S(a[0], env) : formatWith(a[0] as FormatInput, S(a[1], env), env.cul)));

function tri(v: unknown, dflt: boolean, env: Env): boolean {
  if (isNil(v)) return dflt;
  const n = N(v, env);
  return n === -2 ? dflt : n !== 0;
}

function fmtNumberVb(a: unknown[], env: Env, mode: 'n' | 'c' | 'p'): string {
  let x = N(a[0], env);
  const digits = a.length > 1 && !isNil(a[1]) && N(a[1], env) >= 0 ? N(a[1], env) : 2;
  const lead = tri(a[2], true, env);
  const parens = tri(a[3], false, env);
  const group = tri(a[4], true, env);
  if (mode === 'p') x *= 100;
  const neg = x < 0;
  const spec = (mode === 'c' ? 'C' : 'N') + digits;
  let s = formatNumberStandard(Math.abs(x), group ? spec : (mode === 'c' ? 'C' : 'F') + digits, env.cul) ?? String(x);
  if (!group && mode === 'c') s = s.split(env.cul.grp).join('');
  if (!lead) s = s.replace(/^0(?=[.,])/, '');
  if (mode === 'p') s += env.cul.pctSpace ? ' %' : '%';
  if (neg && /[1-9]/.test(s)) s = parens ? '(' + s + ')' : '-' + s;
  return s;
}
defFn('FormatNumber', 1, 5, (a, env) => fmtNumberVb(a, env, 'n'));
defFn('FormatCurrency', 1, 5, (a, env) => fmtNumberVb(a, env, 'c'));
defFn('FormatPercent', 1, 5, (a, env) => fmtNumberVb(a, env, 'p'));
defFn('FormatDateTime', 1, 2, (a, env) => {
  const d = toDate(a[0], env.cul);
  const m = a.length > 1 && !isNil(a[1]) ? N(a[1], env) : 0;
  switch (m) {
    case 1: return formatDateStandard(d, 'D', env.cul);
    case 2: return formatDateStandard(d, 'd', env.cul);
    case 3: return formatDateStandard(d, 'T', env.cul);
    case 4: return formatDateStandard(d, 't', env.cul);
    default: return toStr(d, env.cul);
  }
});

// ------------------------------------------------------------------ conversions

defFn('CStr', 1, 1, (a, env) => S(a[0], env));
defFn('CInt', 1, 1, (a, env) => toInt(a[0], env.cul));
defFn('CLng', 1, 1, (a, env) => toInt(a[0], env.cul));
defFn('CShort', 1, 1, (a, env) => toInt(a[0], env.cul));
defFn('CByte', 1, 1, (a, env) => toInt(a[0], env.cul));
defFn('CUInt', 1, 1, (a, env) => toInt(a[0], env.cul));
defFn('CULng', 1, 1, (a, env) => toInt(a[0], env.cul));
defFn('CUShort', 1, 1, (a, env) => toInt(a[0], env.cul));
defFn('CSByte', 1, 1, (a, env) => toInt(a[0], env.cul));
defFn('CDbl', 1, 1, (a, env) => N(a[0], env));
defFn('CSng', 1, 1, (a, env) => Math.fround(N(a[0], env)));
defFn('CDec', 1, 1, (a, env) => N(a[0], env));
defFn('CBool', 1, 1, (a) => toBool(a[0]));
defFn('CDate', 1, 1, (a, env) => toDate(a[0], env.cul));
defFn('CChar', 1, 1, (a, env) => S(a[0], env)[0] ?? '');
defFn('CObj', 1, 1, (a) => a[0]);

function convertTo(v: unknown, type: string, env: Env): unknown {
  switch (type) {
    case 'string': return S(v, env);
    case 'integer': case 'int32': case 'long': case 'int64': case 'short': case 'int16': case 'byte': return toInt(v, env.cul);
    case 'double': case 'decimal': case 'single': return N(v, env);
    case 'boolean': return toBool(v);
    case 'date': case 'datetime': return toDate(v, env.cul);
    case 'char': return S(v, env)[0] ?? '';
    default: return v;
  }
}
function typeNodeName(n: Node): string {
  if (n.k === 'id') return n.l;
  if (n.k === 'mem') return n.l;
  return '';
}
defLazy('CType', 2, 2, (args, env) => convertTo(evalNode(args[0], env), typeNodeName(args[1]), env));
defLazy('DirectCast', 2, 2, (args, env) => evalNode(args[0], env));
defLazy('TryCast', 2, 2, (args, env) => evalNode(args[0], env));

defFn('Int', 1, 1, (a, env) => Math.floor(N(a[0], env)));
defFn('Fix', 1, 1, (a, env) => Math.trunc(N(a[0], env)));

// ------------------------------------------------------------------ inspection

defFn('IsNumeric', 1, 1, (a, env) => typeof a[0] !== 'boolean' && isNumericValue(a[0], env.cul));
defFn('IsNothing', 1, 1, (a) => isNil(a[0]));
defFn('IsDBNull', 1, 1, (a) => isNil(a[0]));
defFn('IsDate', 1, 1, (a, env) => isDateValue(a[0], env.cul));
defFn('IsArray', 1, 1, (a) => Array.isArray(a[0]));
defFn('IsError', 1, 1, () => false);
defFn('IsReference', 1, 1, (a) => typeof a[0] === 'object' && a[0] !== null);
defFn('TypeName', 1, 1, (a) => typeName(a[0]));
defFn('VarType', 1, 1, (a) => {
  const v = a[0];
  if (isNil(v)) return 1;
  if (typeof v === 'string') return 8;
  if (typeof v === 'boolean') return 11;
  if (typeof v === 'number') return Number.isInteger(v) ? 3 : 5;
  if (v instanceof Date) return 7;
  return Array.isArray(v) ? 8192 : 9;
});

// ------------------------------------------------------------------ dates

defFn('Now', 0, 0, () => new Date());
defFn('Today', 0, 0, () => { const d = new Date(); return mkDate(d.getFullYear(), d.getMonth(), d.getDate()); });
defFn('Date', 0, 0, () => { const d = new Date(); return mkDate(d.getFullYear(), d.getMonth(), d.getDate()); });
defFn('TimeString', 0, 0, () => formatDateStandard(new Date(), 'T', getCulture('en-US')).replace(/^(\d):/, '0$1:'));
defFn('DateString', 0, 0, () => formatDateStandard(new Date(), 'd', getCulture('en-US')));
defFn('Timer', 0, 0, () => { const d = new Date(); return d.getHours() * 3600 + d.getMinutes() * 60 + d.getSeconds() + d.getMilliseconds() / 1000; });
defFn('TimeOfDay', 0, 0, () => new Date());
defFn('DateAdd', 3, 3, (a, env) => dateAdd(S(a[0], env), N(a[1], env), toDate(a[2], env.cul)));
defFn('DateDiff', 3, 5, (a, env) => dateDiff(S(a[0], env), toDate(a[1], env.cul), toDate(a[2], env.cul), a.length > 3 && !isNil(a[3]) && N(a[3], env) === 2 ? 1 : 0));
defFn('DatePart', 2, 4, (a, env) => datePart(S(a[0], env), toDate(a[1], env.cul), a.length > 2 && !isNil(a[2]) ? N(a[2], env) : 1));
defFn('Year', 1, 1, (a, env) => toDate(a[0], env.cul).getFullYear());
defFn('Month', 1, 1, (a, env) => toDate(a[0], env.cul).getMonth() + 1);
defFn('Day', 1, 1, (a, env) => toDate(a[0], env.cul).getDate());
defFn('Hour', 1, 1, (a, env) => toDate(a[0], env.cul).getHours());
defFn('Minute', 1, 1, (a, env) => toDate(a[0], env.cul).getMinutes());
defFn('Second', 1, 1, (a, env) => toDate(a[0], env.cul).getSeconds());
defFn('Weekday', 1, 2, (a, env) => vbWeekday(toDate(a[0], env.cul), a.length > 1 && !isNil(a[1]) ? N(a[1], env) : 1));
defFn('MonthName', 1, 2, (a, env) => {
  const m = N(a[0], env);
  if (m < 1 || m > 12) throw new VbError("L'argument « Month » doit être compris entre 1 et 12.");
  return a.length > 1 && toBool(a[1]) ? env.cul.monthsShort[m - 1] : env.cul.months[m - 1];
});
defFn('WeekdayName', 1, 3, (a, env) => {
  const w = N(a[0], env);
  if (w < 1 || w > 7) throw new VbError("L'argument « Weekday » doit être compris entre 1 et 7.");
  const fd = a.length > 2 && !isNil(a[2]) && N(a[2], env) !== 0 ? N(a[2], env) - 1 : env.cul.firstDay;
  const idx = (w - 1 + fd) % 7;
  return a.length > 1 && toBool(a[1]) ? env.cul.daysShort[idx] : env.cul.days[idx];
});
defFn('DateSerial', 3, 3, (a, env) => {
  let y = N(a[0], env);
  if (y >= 0 && y < 30) y += 2000;
  else if (y >= 30 && y < 100) y += 1900;
  return mkDate(y, N(a[1], env) - 1, N(a[2], env));
});
defFn('TimeSerial', 3, 3, (a, env) => mkDate(1899, 11, 30, N(a[0], env), N(a[1], env), N(a[2], env)));
defFn('DateValue', 1, 1, (a, env) => { const d = toDate(a[0], env.cul); return mkDate(d.getFullYear(), d.getMonth(), d.getDate()); });
defFn('TimeValue', 1, 1, (a, env) => { const d = toDate(a[0], env.cul); return mkDate(1899, 11, 30, d.getHours(), d.getMinutes(), d.getSeconds()); });
aliasFn('datetime.now', 'Now'); aliasFn('datetime.today', 'Today'); aliasFn('date.now', 'Now'); aliasFn('date.today', 'Today');
aliasFn('datetime.utcnow', 'Now');
defFn('datetime.parse', 1, 2, (a, env) => toDate(a[0], env.cul));
aliasFn('date.parse', 'datetime.parse');
defFn('datetime.daysinmonth', 2, 2, (a, env) => daysInMonth(N(a[0], env), N(a[1], env) - 1));
defFn('datetime.isleapyear', 1, 1, (a, env) => { const y = N(a[0], env); return (y % 4 === 0 && y % 100 !== 0) || y % 400 === 0; });
defFn('datetime.compare', 2, 2, (a, env) => compareValues(a[0], a[1], env.cul));

// ------------------------------------------------------------------ maths

defFn('Round', 1, 3, (a, env) => {
  const x = N(a[0], env);
  const d = a.length > 1 && !isNil(a[1]) ? N(a[1], env) : 0;
  const mode = a.length > 2 ? N(a[2], env) : 0;
  return mode === 1 ? awayRound(x, d) : bankersRound(x, d);
});
defFn('Math.Round', 1, 3, (a, env) => {
  const x = N(a[0], env);
  let d = 0, mode = 0;
  if (a.length === 2) {
    // Round(x, digits) ou Round(x, MidpointRounding) : l'énumération vaut 0/1 comme un nombre de décimales ; cas ambigu -> décimales
    d = N(a[1], env);
  } else if (a.length === 3) { d = N(a[1], env); mode = N(a[2], env); }
  return mode === 1 ? awayRound(x, d) : bankersRound(x, d);
});
defFn('Abs', 1, 1, (a, env) => Math.abs(N(a[0], env)));
defFn('Sign', 1, 1, (a, env) => Math.sign(N(a[0], env)));
defFn('Sqr', 1, 1, (a, env) => Math.sqrt(N(a[0], env)));
defFn('Exp', 1, 1, (a, env) => Math.exp(N(a[0], env)));
defFn('Log', 1, 2, (a, env) => (a.length > 1 ? Math.log(N(a[0], env)) / Math.log(N(a[1], env)) : Math.log(N(a[0], env))));
defFn('Sin', 1, 1, (a, env) => Math.sin(N(a[0], env)));
defFn('Cos', 1, 1, (a, env) => Math.cos(N(a[0], env)));
defFn('Tan', 1, 1, (a, env) => Math.tan(N(a[0], env)));
defFn('Atn', 1, 1, (a, env) => Math.atan(N(a[0], env)));
defFn('Rnd', 0, 1, () => Math.random());
defFn('Randomize', 0, 1, () => null);
defFn('Ceiling', 1, 1, (a, env) => Math.ceil(N(a[0], env)));
defFn('Floor', 1, 1, (a, env) => Math.floor(N(a[0], env)));
for (const f of ['Abs', 'Sign', 'Exp', 'Sin', 'Cos', 'Tan', 'Floor', 'Ceiling']) aliasFn('math.' + f, f);
aliasFn('math.sqrt', 'Sqr'); aliasFn('math.atan', 'Atn'); aliasFn('math.log', 'Log');
defFn('math.log10', 1, 1, (a, env) => Math.log10(N(a[0], env)));
defFn('math.pow', 2, 2, (a, env) => Math.pow(N(a[0], env), N(a[1], env)));
defFn('math.max', 2, 2, (a, env) => Math.max(N(a[0], env), N(a[1], env)));
defFn('math.min', 2, 2, (a, env) => Math.min(N(a[0], env), N(a[1], env)));
defFn('math.truncate', 1, 1, (a, env) => Math.trunc(N(a[0], env)));
defFn('math.asin', 1, 1, (a, env) => Math.asin(N(a[0], env)));
defFn('math.acos', 1, 1, (a, env) => Math.acos(N(a[0], env)));
defFn('math.atan2', 2, 2, (a, env) => Math.atan2(N(a[0], env), N(a[1], env)));
defFn('math.sinh', 1, 1, (a, env) => Math.sinh(N(a[0], env)));
defFn('math.cosh', 1, 1, (a, env) => Math.cosh(N(a[0], env)));
defFn('math.tanh', 1, 1, (a, env) => Math.tanh(N(a[0], env)));
defFn('math.log2', 1, 1, (a, env) => Math.log2(N(a[0], env)));
defFn('math.divrem', 2, 2, (a, env) => Math.trunc(N(a[0], env) / N(a[1], env)));
aliasFn('decimal.round', 'Math.Round'); aliasFn('decimal.truncate', 'math.truncate'); aliasFn('decimal.floor', 'Floor');
aliasFn('decimal.ceiling', 'Ceiling'); aliasFn('decimal.abs', 'Abs');
defFn('RGB', 3, 3, (a, env) => '#' + [0, 1, 2].map((i) => Math.max(0, Math.min(255, N(a[i], env))).toString(16).toUpperCase().padStart(2, '0')).join(''));
defFn('UBound', 1, 2, (a) => (Array.isArray(a[0]) ? a[0].length - 1 : -1));
defFn('LBound', 1, 2, () => 0);
defFn('Array', 0, 255, (a) => a.slice());

// ------------------------------------------------------------------ Convert / String / parse

const toI = (a: unknown[], env: Env): number => toInt(a[0], env.cul);
for (const n of ['ToInt32', 'ToInt16', 'ToInt64', 'ToByte', 'ToUInt32']) defFn('convert.' + n, 1, 2, (a, env) => toI(a, env));
for (const n of ['ToDouble', 'ToDecimal', 'ToSingle']) defFn('convert.' + n, 1, 2, (a, env) => N(a[0], env));
defFn('convert.ToBoolean', 1, 1, (a) => toBool(a[0]));
defFn('convert.ToDateTime', 1, 2, (a, env) => toDate(a[0], env.cul));
defFn('convert.ToString', 1, 2, (a, env) => {
  if (typeof a[0] === 'number' && typeof a[1] === 'number') return Math.trunc(a[0]).toString(a[1]).toUpperCase();
  return S(a[0], env);
});
defFn('convert.ToChar', 1, 1, (a, env) => (typeof a[0] === 'number' ? String.fromCharCode(a[0]) : S(a[0], env)[0] ?? ''));

function toBase64(bytes: Uint8Array): string {
  let bin = '';
  for (let i = 0; i < bytes.length; i += 0x8000) bin += String.fromCharCode(...bytes.subarray(i, i + 0x8000));
  return btoa(bin);
}
defFn('convert.ToBase64String', 1, 3, (a) => {
  const v = a[0];
  if (v instanceof Uint8Array) return toBase64(v);
  if (typeof v === 'string') return v; // champ déjà encodé (cas courant des images BC)
  if (isNil(v)) return '';
  if (Array.isArray(v)) return toBase64(Uint8Array.from(v.map((x) => Number(x) & 255)));
  throw new VbError('ToBase64String : tableau d\'octets attendu');
});
defFn('convert.FromBase64String', 1, 1, (a, env) => {
  const bin = atob(S(a[0], env));
  const out = new Uint8Array(bin.length);
  for (let i = 0; i < bin.length; i++) out[i] = bin.charCodeAt(i);
  return out;
});
defFn('string.Format', 1, 255, (a, env) => {
  const rest = a.length === 2 && Array.isArray(a[1]) ? (a[1] as unknown[]) : a.slice(1);
  return formatComposite(S(a[0], env), rest, env);
});
defFn('string.Join', 2, 255, (a, env) => {
  const sep = S(a[0], env);
  const items = a.length === 2 && Array.isArray(a[1]) ? (a[1] as unknown[]) : a.slice(1);
  return items.map((x) => S(x, env)).join(sep);
});
defFn('string.Concat', 1, 255, (a, env) => a.map((x) => (Array.isArray(x) ? x.map((y) => S(y, env)).join('') : S(x, env))).join(''));
defFn('string.IsNullOrEmpty', 1, 1, (a) => isNil(a[0]) || a[0] === '');
defFn('string.IsNullOrWhiteSpace', 1, 1, (a) => isNil(a[0]) || (typeof a[0] === 'string' && a[0].trim() === ''));
defFn('string.Equals', 2, 3, (a) => a[0] === a[1]);
defFn('string.Compare', 2, 3, (a, env) => (a.length > 2 && toBool(a[2]) ? S(a[0], env).toLowerCase() < S(a[1], env).toLowerCase() ? -1 : S(a[0], env).toLowerCase() > S(a[1], env).toLowerCase() ? 1 : 0 : compareValues(a[0], a[1], env.cul)));
function parseOrThrow(a: unknown[], env: Env): number {
  if (typeof a[0] === 'number') return a[0];
  const s = S(a[0], env);
  const cul = a[1] && typeof a[1] === 'object' && '__culture' in (a[1] as object) ? getCulture((a[1] as { __culture: string }).__culture) : env.cul;
  const n = parseNumber(s, cul);
  if (n === null) throw new VbError(`La chaîne d'entrée « ${s} » n'était pas au bon format.`);
  return n;
}
for (const n of ['decimal.Parse', 'double.Parse', 'single.Parse']) defFn(n, 1, 3, parseOrThrow);
for (const n of ['int32.Parse', 'int64.Parse', 'integer.Parse', 'long.Parse', 'int16.Parse']) defFn(n, 1, 3, (a, env) => Math.trunc(parseOrThrow(a, env)));
defFn('boolean.Parse', 1, 1, (a) => toBool(a[0]));
defFn('char.IsDigit', 1, 2, (a, env) => /^\d$/.test(S(a[0], env)[0] ?? ''));
defFn('char.IsLetter', 1, 2, (a, env) => /^\p{L}$/u.test(S(a[0], env)[0] ?? ''));
defFn('char.IsWhiteSpace', 1, 2, (a, env) => /^\s$/.test(S(a[0], env)[0] ?? ''));
defFn('char.IsUpper', 1, 2, (a, env) => /^\p{Lu}$/u.test(S(a[0], env)[0] ?? ''));
defFn('char.IsLower', 1, 2, (a, env) => /^\p{Ll}$/u.test(S(a[0], env)[0] ?? ''));
defFn('Nz', 1, 2, (a) => (isNil(a[0]) ? (a.length > 1 ? a[1] : 0) : a[0]));
defFn('Environment.GetEnvironmentVariable', 1, 1, () => null);

// ------------------------------------------------------------------ logique (lazy)

defLazy('IIf', 3, 3, (args, env) => (toBool(evalNode(args[0], env)) ? evalNode(args[1], env) : evalNode(args[2], env)));
defLazy('If', 2, 3, (args, env) => {
  if (args.length === 3) return toBool(evalNode(args[0], env)) ? evalNode(args[1], env) : evalNode(args[2], env);
  const v = evalNode(args[0], env);
  return isNil(v) ? evalNode(args[1], env) : v;
});
defLazy('Switch', 2, 255, (args, env) => {
  if (args.length % 2 !== 0) throw new VbError("Switch : le nombre d'arguments doit être pair.");
  for (let i = 0; i < args.length; i += 2) if (toBool(evalNode(args[i], env))) return evalNode(args[i + 1], env);
  return null;
});
defLazy('Choose', 2, 255, (args, env) => {
  const idx = toInt(evalNode(args[0], env), env.cul);
  if (args.length === 2) {
    const v = evalNode(args[1], env);
    if (Array.isArray(v)) return idx >= 1 && idx <= v.length ? v[idx - 1] : null;
    return idx === 1 ? v : null;
  }
  if (idx < 1 || idx >= args.length) return null;
  return evalNode(args[idx], env);
});

// ------------------------------------------------------------------ agrégats

function mapRows(env: Env, rows: Row[], expr: Node, count = rows.length): unknown[] {
  const sr = env.row, sn = env.rowNumber, ss = env.rows;
  const out: unknown[] = [];
  try {
    for (let i = 0; i < count; i++) {
      env.row = rows[i];
      env.rowNumber = i + 1;
      env.rows = rows;
      out.push(evalNode(expr, env));
    }
  } finally {
    env.row = sr;
    env.rowNumber = sn;
    env.rows = ss;
  }
  return out;
}

function evalAt(env: Env, rows: Row[], i: number, expr: Node): unknown {
  const sr = env.row, sn = env.rowNumber, ss = env.rows;
  env.row = rows[i];
  env.rowNumber = i + 1;
  env.rows = rows;
  try {
    return evalNode(expr, env);
  } finally {
    env.row = sr;
    env.rowNumber = sn;
    env.rows = ss;
  }
}

function scopeOf(args: Node[], idx: number, env: Env): Row[] {
  const sc = args.length > idx ? evalNode(args[idx], env) : null;
  return rowsForScope(env, isNil(sc) ? null : S(sc, env));
}

function nums(vals: unknown[], env: Env): number[] {
  const out: number[] = [];
  for (const v of vals) {
    if (isNil(v)) continue;
    if (typeof v === 'number') { if (!Number.isNaN(v)) out.push(v); continue; }
    if (typeof v === 'string') { const n = v === '' ? null : parseNumber(v, env.cul); if (n !== null) out.push(n); continue; }
    if (typeof v === 'boolean') out.push(v ? -1 : 0);
  }
  return out;
}

function variance(xs: number[], pop: boolean): number | null {
  const n = xs.length;
  if (n === 0 || (!pop && n === 1)) return null;
  const mean = xs.reduce((s, x) => s + x, 0) / n;
  const ss = xs.reduce((s, x) => s + (x - mean) * (x - mean), 0);
  return ss / (pop ? n : n - 1);
}

function pickExtreme(vals: unknown[], env: Env, sign: 1 | -1): unknown {
  let best: unknown = null;
  let have = false;
  for (const v of vals) {
    if (isNil(v)) continue;
    if (!have || compareValues(v, best, env.cul) * sign > 0) { best = v; have = true; }
  }
  return best;
}

function applyAgg(name: string, vals: unknown[], env: Env): unknown {
  switch (name) {
    case 'sum': return nums(vals, env).reduce((s, x) => s + x, 0);
    case 'count': return vals.filter((v) => !isNil(v)).length;
    case 'countrows': return vals.length;
    case 'countdistinct': return new Set(vals.filter((v) => !isNil(v)).map((v) => S(v, env))).size;
    case 'avg': { const x = nums(vals, env); return x.length ? x.reduce((s, y) => s + y, 0) / x.length : null; }
    case 'min': return pickExtreme(vals, env, -1);
    case 'max': return pickExtreme(vals, env, 1);
    case 'first': return vals.length ? vals[0] : null;
    case 'last': return vals.length ? vals[vals.length - 1] : null;
    case 'stdev': { const v = variance(nums(vals, env), false); return v === null ? null : Math.sqrt(v); }
    case 'stdevp': { const v = variance(nums(vals, env), true); return v === null ? null : Math.sqrt(v); }
    case 'var': return variance(nums(vals, env), false);
    case 'varp': return variance(nums(vals, env), true);
    case 'aggregate': { const x = nums(vals, env); return x.length ? x.reduce((s, y) => s + y, 0) : vals.length ? vals[0] : null; }
    default: throw new VbError(`Fonction d'agrégat inconnue : ${name}`);
  }
}

function defAgg(name: string): void {
  const key = name.toLowerCase();
  defLazy(name, 1, 2, (args, env) => {
    const rows = scopeOf(args, 1, env);
    if (key === 'first') return rows.length ? evalAt(env, rows, 0, args[0]) : null;
    if (key === 'last') return rows.length ? evalAt(env, rows, rows.length - 1, args[0]) : null;
    return applyAgg(key, mapRows(env, rows, args[0]), env);
  });
}
for (const n of ['First', 'Last', 'Sum', 'CountDistinct', 'Avg', 'StDev', 'StDevP', 'Var', 'VarP', 'Aggregate']) defAgg(n);
defLazy('Count', 0, 2, (args, env) => {
  if (args.length === 0) return scopeOf(args, 1, env).length;
  return applyAgg('count', mapRows(env, scopeOf(args, 1, env), args[0]), env);
});
defLazy('CountRows', 0, 1, (args, env) => scopeOf(args, 0, env).length);
defLazy('Min', 1, 2, (args, env) => aggMinMax(args, env, -1));
defLazy('Max', 1, 2, (args, env) => aggMinMax(args, env, 1));
function aggMinMax(args: Node[], env: Env, sign: 1 | -1): unknown {
  if (args.length === 2) {
    const second = evalNode(args[1], env);
    if (typeof second !== 'string' && !isNil(second)) {
      // Max(a, b) / Min(a, b) : variante scalaire tolérée
      const first = evalNode(args[0], env);
      return compareValues(first, second, env.cul) * sign >= 0 ? first : second;
    }
    const rows = rowsForScope(env, isNil(second) ? null : (second as string));
    return pickExtreme(mapRows(env, rows, args[0]), env, sign);
  }
  return pickExtreme(mapRows(env, scopeOf(args, 1, env), args[0]), env, sign);
}
defLazy('RunningValue', 2, 3, (args, env) => {
  const fn = typeNodeName(args[1]).toLowerCase();
  const rows = scopeOf(args, 2, env);
  if (rows.length === 0) return applyAgg(fn, [], env);
  const idx = currentIndex(env, rows);
  return applyAgg(fn, mapRows(env, rows, args[0], idx + 1), env);
});
defLazy('RowNumber', 0, 1, (args, env) => {
  const rows = scopeOf(args, 0, env);
  if (env.rowNumber !== undefined && args.length === 0) return env.rowNumber;
  if (rows.length === 0) return env.rowNumber ?? 1;
  return currentIndex(env, rows) + 1;
});
defLazy('Previous', 1, 2, (args, env) => {
  const rows = scopeOf(args, 1, env);
  const idx = currentIndex(env, rows);
  return idx > 0 ? evalAt(env, rows, idx - 1, args[0]) : null;
});
defLazy('InScope', 1, 1, (args, env) => scopeKnown(env, evalNode(args[0], env)));
defLazy('Level', 0, 1, () => 0);

// ------------------------------------------------------------------ Lookup

function datasetRows(env: Env, name: unknown): Row[] {
  const n = S(name, env);
  const d = env.ctx.datasets ? ciGet(env.ctx.datasets, n) : undefined;
  if (Array.isArray(d)) return d as Row[];
  const s = env.ctx.scopes ? ciGet(env.ctx.scopes, n) : undefined;
  if (Array.isArray(s)) return s as Row[];
  return [];
}

defLazy('Lookup', 4, 4, (args, env) => {
  const key = evalNode(args[0], env);
  const rows = datasetRows(env, evalNode(args[3], env));
  for (const r of rows) {
    if (withRowOnly(env, r, () => valuesEqual(evalNode(args[1], env), key, env.cul))) return withRowOnly(env, r, () => evalNode(args[2], env));
  }
  return null;
});
defLazy('LookupSet', 4, 4, (args, env) => {
  const key = evalNode(args[0], env);
  const rows = datasetRows(env, evalNode(args[3], env));
  const out: unknown[] = [];
  for (const r of rows) {
    if (withRowOnly(env, r, () => valuesEqual(evalNode(args[1], env), key, env.cul))) out.push(withRowOnly(env, r, () => evalNode(args[2], env)));
  }
  return out;
});
defLazy('MultiLookup', 4, 4, (args, env) => {
  const keys = evalNode(args[0], env);
  const rows = datasetRows(env, evalNode(args[3], env));
  const out: unknown[] = [];
  for (const k of Array.isArray(keys) ? keys : [keys]) {
    let found: unknown = null;
    for (const r of rows) {
      if (withRowOnly(env, r, () => valuesEqual(evalNode(args[1], env), k, env.cul))) { found = withRowOnly(env, r, () => evalNode(args[2], env)); break; }
    }
    out.push(found);
  }
  return out;
});
