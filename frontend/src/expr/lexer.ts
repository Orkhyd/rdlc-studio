// Analyse lexicale VB.NET (tolérante : ne lève jamais d'exception, couvre toute la source).

import { getCulture } from './culture.ts';
import { parseDateStr } from './dates.ts';

export type RawKind = 'ws' | 'nl' | 'comment' | 'ident' | 'number' | 'string' | 'date' | 'char' | 'op' | 'error';

export interface RawTok {
  t: RawKind;
  s: number;
  e: number;
  /** Valeur : nombre, chaîne (sans guillemets), Date, ou nom d'identifiant. */
  v?: string | number | Date;
  err?: string;
}

const ID_START = /[\p{L}_]/u;
const ID_PART = /[\p{L}\p{N}_]/u;

const OPS2 = new Set(['<=', '>=', '<>', '<<', '>>', '+=', '-=', '*=', '/=', '\\=', '&=', '^=', ':=']);
const OPS1 = new Set(['+', '-', '*', '/', '\\', '^', '&', '=', '<', '>', '(', ')', ',', '.', '!', '{', '}', ':']);

const EN = getCulture('en-US');

function isDigit(c: string | undefined): boolean {
  return c !== undefined && c >= '0' && c <= '9';
}

export function lex(src: string, from = 0): RawTok[] {
  const out: RawTok[] = [];
  const n = src.length;
  let i = from;
  // dernier jeton significatif (pour distinguer « .5 » de « x.y »)
  let prevSig = null as RawTok | null;
  const push = (t: RawTok): void => {
    out.push(t);
    if (t.t !== 'ws' && t.t !== 'nl' && t.t !== 'comment') prevSig = t;
  };
  while (i < n) {
    const c = src[i];
    // espaces
    if (c === ' ' || c === '\t' || c === ' ' || c === '\r' || c === '\f' || c === '\v') {
      let j = i + 1;
      while (j < n && (src[j] === ' ' || src[j] === '\t' || src[j] === ' ' || src[j] === '\r' || src[j] === '\f' || src[j] === '\v')) j++;
      push({ t: 'ws', s: i, e: j });
      i = j;
      continue;
    }
    if (c === '\n') {
      push({ t: 'nl', s: i, e: i + 1 });
      i++;
      continue;
    }
    // commentaire
    if (c === "'" || c === '‘' || c === '’') {
      let j = i + 1;
      while (j < n && src[j] !== '\n') j++;
      if (src[j - 1] === '\r') j--;
      push({ t: 'comment', s: i, e: j });
      i = j;
      continue;
    }
    // chaîne
    if (c === '"' || c === '“' || c === '”') {
      let j = i + 1;
      let v = '';
      let closed = false;
      while (j < n) {
        const d = src[j];
        if (d === '"' || d === '“' || d === '”') {
          if (src[j + 1] === '"' || src[j + 1] === '“' || src[j + 1] === '”') { v += '"'; j += 2; continue; }
          closed = true;
          j++;
          break;
        }
        v += d;
        j++;
      }
      if (!closed) {
        push({ t: 'string', s: i, e: j, v, err: 'Chaîne non terminée (guillemet manquant)' });
        i = j;
        continue;
      }
      // littéral caractère "x"c
      if ((src[j] === 'c' || src[j] === 'C') && v.length === 1 && !(j + 1 < n && ID_PART.test(src[j + 1]))) {
        push({ t: 'char', s: i, e: j + 1, v });
        i = j + 1;
        continue;
      }
      push({ t: 'string', s: i, e: j, v });
      i = j;
      continue;
    }
    // date #...#
    if (c === '#') {
      let j = i + 1;
      while (j < n && src[j] !== '#' && src[j] !== '\n') j++;
      if (src[j] === '#') {
        const body = src.slice(i + 1, j).trim();
        const d = parseDateStr(body, EN);
        if (d) push({ t: 'date', s: i, e: j + 1, v: d });
        else push({ t: 'error', s: i, e: j + 1, err: `Littéral de date invalide : ${src.slice(i, j + 1)}` });
        i = j + 1;
        continue;
      }
      push({ t: 'error', s: i, e: i + 1, err: "Caractère '#' inattendu" });
      i++;
      continue;
    }
    // nombres
    if (isDigit(c) || (c === '.' && isDigit(src[i + 1]) && !(prevSig && (prevSig.t === 'ident' || (prevSig.t === 'op' && src[prevSig.s] === ')'))))) {
      let j = i;
      while (j < n && isDigit(src[j])) j++;
      if (src[j] === '.' && isDigit(src[j + 1])) {
        j++;
        while (j < n && isDigit(src[j])) j++;
      } else if (src[j] === '.' && j > i && !ID_START.test(src[j + 1] ?? ' ') && src[j + 1] !== '.') {
        j++; // « 5. »
      }
      if ((src[j] === 'e' || src[j] === 'E') && (isDigit(src[j + 1]) || ((src[j + 1] === '+' || src[j + 1] === '-') && isDigit(src[j + 2])))) {
        j += 2;
        while (j < n && isDigit(src[j])) j++;
      }
      const v = Number(src.slice(i, j));
      // suffixes de type
      const rest = src.slice(j, j + 2).toUpperCase();
      let suf = 0;
      if (rest[0] === '%' || rest[0] === '@' || rest[0] === '#') suf = 1;
      else if (rest[0] === '!' && !(j + 1 < n && ID_START.test(src[j + 1]))) suf = 1;
      else if ('DFRSIL'.includes(rest[0] ?? '~') && !(j + 1 < n && ID_PART.test(src[j + 1]))) suf = 1;
      else if ((rest === 'US' || rest === 'UI' || rest === 'UL') && !(j + 2 < n && ID_PART.test(src[j + 2]))) suf = 2;
      j += suf;
      push({ t: 'number', s: i, e: j, v });
      i = j;
      continue;
    }
    // hexa / octal &H.. &O..
    if (c === '&' && /^&[HhOo][0-9A-Fa-f]/.test(src.slice(i, i + 3))) {
      const isHex = src[i + 1] === 'H' || src[i + 1] === 'h';
      let j = i + 2;
      const re = isHex ? /[0-9A-Fa-f]/ : /[0-7]/;
      while (j < n && re.test(src[j])) j++;
      const v = parseInt(src.slice(i + 2, j), isHex ? 16 : 8);
      if (src[j] === '&' || src[j] === '%' || src[j] === 'S' || src[j] === 'L' || src[j] === 'I') {
        if (!(j + 1 < n && ID_PART.test(src[j + 1]))) j++;
      }
      push({ t: 'number', s: i, e: j, v });
      i = j;
      continue;
    }
    // identifiant (ou [identifiant])
    if (c === '[') {
      const j = src.indexOf(']', i + 1);
      if (j > i + 1 && src.slice(i + 1, j).indexOf('\n') < 0) {
        push({ t: 'ident', s: i, e: j + 1, v: src.slice(i + 1, j) });
        i = j + 1;
        continue;
      }
    }
    if (ID_START.test(c)) {
      let j = i + 1;
      while (j < n && ID_PART.test(src[j])) j++;
      const text = src.slice(i, j);
      // continuation de ligne « _ » en fin de ligne
      if (text === '_') {
        const m = /^[ \t\r]*\n/.exec(src.slice(j));
        if (m) {
          push({ t: 'ws', s: i, e: j + m[0].length });
          i = j + m[0].length;
          continue;
        }
      }
      let e = j;
      let v = text;
      if (src[j] === '$') { e = j + 1; v = text; }
      push({ t: 'ident', s: i, e, v });
      i = e;
      continue;
    }
    // opérateurs
    const two = src.slice(i, i + 2);
    if (OPS2.has(two)) {
      push({ t: 'op', s: i, e: i + 2, v: two });
      i += 2;
      continue;
    }
    if (OPS1.has(c)) {
      push({ t: 'op', s: i, e: i + 1, v: c });
      i++;
      continue;
    }
    push({ t: 'error', s: i, e: i + 1, err: `Caractère inattendu '${c}'` });
    i++;
  }
  return out;
}
