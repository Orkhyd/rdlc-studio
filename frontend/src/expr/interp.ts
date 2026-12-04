// Interprète d'AST : opérateurs VB, accès Fields!/Parameters!/Globals!…, appels de fonctions et méthodes.

import { CONSTS, REGISTRY } from './env.ts';
import type { Env, FnDef } from './env.ts';
import { callMethod, getProp, mkTs } from './methods.ts';
import type { Node } from './parser.ts';
import {
  VbDict, VbError, VbList, VbStringBuilder, compareValues, isFieldsCollection, toBool, toNum, toStr, tryNum, typeName, valuesEqual,
} from './values.ts';
import type { FieldsCollection } from './values.ts';
import { dateToStr } from './dates.ts';
import { bankersRound, parseNumber } from './num.ts';

// ---------------------------------------------------------------- accès insensible à la casse

const LC = new WeakMap<object, { n: number; m: Map<string, string> }>();

/** Retourne la clé réelle (casse du jeu de données) correspondant à `name`, ou undefined. */
export function ciKey(obj: object, name: string): string | undefined {
  if (Object.prototype.hasOwnProperty.call(obj, name)) return name;
  let c = LC.get(obj);
  const lname = name.toLowerCase();
  if (c) {
    const k = c.m.get(lname);
    if (k !== undefined) return k;
  }
  const keys = Object.keys(obj);
  if (c && c.n === keys.length) return undefined;
  const m = new Map<string, string>();
  for (const k of keys) {
    const lk = k.toLowerCase();
    if (!m.has(lk)) m.set(lk, k);
  }
  c = { n: keys.length, m };
  LC.set(obj, c);
  return m.get(lname);
}

export function ciGet(obj: Record<string, unknown> | undefined | null, name: string): unknown {
  if (!obj) return undefined;
  const k = ciKey(obj, name);
  return k === undefined ? undefined : obj[k];
}

export function ciHas(obj: Record<string, unknown> | undefined | null, name: string): boolean {
  return !!obj && ciKey(obj, name) !== undefined;
}

// ---------------------------------------------------------------- lignes / scopes

type Row = Record<string, unknown>;

export function rowsForScope(env: Env, scope: unknown): Row[] {
  const fallback = env.rows ?? env.ctx.rows ?? (env.row ? [env.row] : []);
  if (scope === null || scope === undefined || scope === '') return fallback;
  const name = String(scope);
  const c = env.ctx;
  const a = c.scopes ? ciGet(c.scopes, name) : undefined;
  if (Array.isArray(a)) return a as Row[];
  const b = c.datasets ? ciGet(c.datasets, name) : undefined;
  if (Array.isArray(b)) return b as Row[];
  return fallback;
}

export function scopeKnown(env: Env, scope: unknown): boolean {
  if (scope === null || scope === undefined) return true;
  const name = String(scope);
  return ciHas(env.ctx.scopes, name) || ciHas(env.ctx.datasets, name);
}

export function currentIndex(env: Env, rows: Row[]): number {
  if (env.rowNumber !== undefined && env.rowNumber >= 1 && env.rowNumber <= rows.length) return env.rowNumber - 1;
  if (env.row) {
    const i = rows.indexOf(env.row);
    if (i >= 0) return i;
  }
  return Math.max(0, Math.min(rows.length - 1, (env.rowNumber ?? 1) - 1));
}

/** Évalue `fn` avec la ligne `i` de `rows` comme ligne courante. */
export function withRow<T>(env: Env, rows: Row[], i: number, fn: () => T): T {
  const sr = env.row, sn = env.rowNumber, ss = env.rows;
  env.row = rows[i];
  env.rowNumber = i + 1;
  env.rows = rows;
  try {
    return fn();
  } finally {
    env.row = sr;
    env.rowNumber = sn;
    env.rows = ss;
  }
}

/** Évalue `fn` avec `row` seul (pas de scope), pour Lookup. */
export function withRowOnly<T>(env: Env, row: Row, fn: () => T): T {
  const sr = env.row;
  env.row = row;
  try {
    return fn();
  } finally {
    env.row = sr;
  }
}

// ---------------------------------------------------------------- références RDL

const MISSING = Symbol('missing');

function fieldLookup(env: Env, name: string): unknown {
  if (env.locals !== null) {
    const f = env.locals.get('fields');
    if (isFieldsCollection(f)) return f.has(name) ? f.get(name) : MISSING;
  }
  const row = env.row;
  if (!row) return MISSING;
  const k = ciKey(row, name);
  if (k === undefined) return MISSING;
  const v = row[k];
  return v === undefined ? null : v;
}

const GLOBAL_DEFAULTS: Record<string, () => unknown> = {
  pagenumber: () => 1, totalpages: () => 1, overallpagenumber: () => 1, overalltotalpages: () => 1,
  executiontime: () => new Date(), reportname: () => 'Report', reportfolder: () => '', reportserverurl: () => '',
  pagename: () => '', 'renderformat.name': () => 'RPL', 'renderformat.isinteractive': () => true, language: () => 'en-US',
};

function evalRef(n: Extract<Node, { k: 'ref' }>, env: Env): unknown {
  const ctx = env.ctx;
  let name = n.name;
  if (name === null) name = toStr(evalNode(n.nameExpr as Node, env), env.cul);
  switch (n.root) {
    case 'fields': {
      const v = fieldLookup(env, name);
      const p = n.prop;
      if (p === 'ismissing') return v === MISSING;
      if (p === 'name') return name;
      if (p === null || p === 'value') return v === MISSING ? null : v;
      throw new VbError(`Propriété « ${p} » non prise en charge pour Fields!${name}`);
    }
    case 'parameters': {
      const p = n.prop;
      const raw = ciGet(ctx.parameters, name);
      const v = raw === undefined ? null : raw;
      if (p === null || p === 'value') return v;
      if (p === 'label') {
        const lb = ciGet(ctx.parameterLabels, name);
        return lb === undefined ? v : lb;
      }
      if (p === 'count') return Array.isArray(v) ? v.length : v === null ? 0 : 1;
      if (p === 'ismultivalue') return Array.isArray(v);
      if (p === 'name') return name;
      throw new VbError(`Propriété « ${p} » non prise en charge pour Parameters!${name}`);
    }
    case 'globals': {
      const g = ciGet(ctx.globals, name);
      if (g !== undefined) return g;
      const d = GLOBAL_DEFAULTS[name.toLowerCase()];
      return d ? d() : null;
    }
    case 'user': {
      const g = ciGet(ctx.user, name);
      if (g !== undefined) return g;
      const l = name.toLowerCase();
      if (l === 'userid') return 'user';
      if (l === 'language') return ctx.culture ?? 'en-US';
      return null;
    }
    case 'reportitems': {
      const v = ctx.reportItems ? ctx.reportItems(name) : null;
      const p = n.prop;
      if (p === null || p === 'value') return v === undefined ? null : v;
      throw new VbError(`Propriété « ${p} » non prise en charge pour ReportItems!${name}`);
    }
    case 'variables': {
      const v = ciGet(ctx.variables, name);
      return v === undefined ? null : v;
    }
    default:
      throw new VbError('DataSets! n\'est pas pris en charge');
  }
}

// ---------------------------------------------------------------- opérateurs

function numArg(v: unknown, env: Env): number {
  return typeof v === 'number' ? v : toNum(v, env.cul);
}

function add(a: unknown, b: unknown, env: Env): unknown {
  if (typeof a === 'number' && typeof b === 'number') return a + b;
  if (a === null || a === undefined) {
    if (b === null || b === undefined) return 0;
    if (typeof b === 'string') return b;
    return toNum(b, env.cul);
  }
  if (b === null || b === undefined) {
    if (typeof a === 'string') return a;
    return toNum(a, env.cul);
  }
  if (typeof a === 'string' && typeof b === 'string') return a + b;
  if (a instanceof Date && typeof b === 'number') return new Date(a.getTime() + b * 86400000);
  if (typeof a === 'number' && b instanceof Date) return new Date(b.getTime() + a * 86400000);
  if (typeof a === 'string' || typeof b === 'string') {
    // chaîne + nombre : addition si la chaîne est numérique, sinon concaténation (tolérant)
    const x = typeof a === 'string' ? (a === '' ? 0 : parseNumber(a, env.cul)) : tryNum(a, env.cul);
    const y = typeof b === 'string' ? (b === '' ? 0 : parseNumber(b, env.cul)) : tryNum(b, env.cul);
    if (x !== null && y !== null) return x + y;
    return toStr(a, env.cul) + toStr(b, env.cul);
  }
  return numArg(a, env) + numArg(b, env);
}

function sub(a: unknown, b: unknown, env: Env): unknown {
  if (typeof a === 'number' && typeof b === 'number') return a - b;
  if (a instanceof Date && b instanceof Date) return mkTs(a.getTime() - b.getTime());
  if (a instanceof Date && typeof b === 'number') return new Date(a.getTime() - b * 86400000);
  return numArg(a, env) - numArg(b, env);
}

const likeCache = new Map<string, RegExp>();

export function likeToRegex(p: string): RegExp {
  let re = likeCache.get(p);
  if (re) return re;
  let s = '^';
  for (let i = 0; i < p.length; i++) {
    const c = p[i];
    if (c === '?') s += '.';
    else if (c === '*') s += '.*';
    else if (c === '#') s += '\\d';
    else if (c === '[') {
      const j = p.indexOf(']', i + 1);
      if (j < 0) { s += '\\['; continue; }
      let body = p.slice(i + 1, j);
      let neg = false;
      if (body.startsWith('!')) { neg = true; body = body.slice(1); }
      body = body.replace(/[\\^\]]/g, '\\$&');
      s += '[' + (neg ? '^' : '') + body + ']';
      i = j;
    } else s += c.replace(/[.*+?^${}()|[\]\\/]/g, '\\$&');
  }
  re = new RegExp(s + '$', 's');
  if (likeCache.size > 500) likeCache.clear();
  likeCache.set(p, re);
  return re;
}

function logic(op: string, a: unknown, b: unknown): unknown {
  if (typeof a === 'boolean' && typeof b === 'boolean') {
    return op === 'and' ? a && b : op === 'or' ? a || b : a !== b;
  }
  if (typeof a === 'number' && typeof b === 'number') {
    return op === 'and' ? a & b : op === 'or' ? a | b : a ^ b;
  }
  const x = toBool(a), y = toBool(b);
  return op === 'and' ? x && y : op === 'or' ? x || y : x !== y;
}

export function binop(op: string, a: unknown, b: unknown, env: Env): unknown {
  switch (op) {
    case '+': return add(a, b, env);
    case '-': return sub(a, b, env);
    case '*': return numArg(a, env) * numArg(b, env);
    case '/': return numArg(a, env) / numArg(b, env);
    case '\\': {
      const d = bankersRound(numArg(b, env));
      if (d === 0) throw new VbError('Division par zéro');
      return Math.trunc(bankersRound(numArg(a, env)) / d);
    }
    case 'mod': {
      const d = numArg(b, env);
      if (d === 0) throw new VbError('Division par zéro');
      return numArg(a, env) % d;
    }
    case '^': return Math.pow(numArg(a, env), numArg(b, env));
    case '&': return toStr(a, env.cul) + toStr(b, env.cul);
    case '=': return compareValues(a, b, env.cul) === 0;
    case '<>': return compareValues(a, b, env.cul) !== 0;
    case '<': return compareValues(a, b, env.cul) < 0;
    case '>': return compareValues(a, b, env.cul) > 0;
    case '<=': return compareValues(a, b, env.cul) <= 0;
    case '>=': return compareValues(a, b, env.cul) >= 0;
    case 'like': return likeToRegex(toStr(b, env.cul)).test(toStr(a, env.cul));
    case 'is': return (a == null && b == null) || a === b;
    case 'isnot': return !((a == null && b == null) || a === b);
    case '<<': return numArg(a, env) << numArg(b, env);
    case '>>': return numArg(a, env) >> numArg(b, env);
    case 'xor': return logic('xor', a, b);
    default: throw new VbError(`Opérateur non pris en charge : ${op}`);
  }
}

// ---------------------------------------------------------------- noms qualifiés

export function normQn(qn: string): string {
  let q = qn;
  if (q.startsWith('system.')) q = q.slice(7);
  if (q.startsWith('microsoft.visualbasic.')) {
    q = q.slice(22);
    const m = /^(strings|interaction|conversion|information|dateandtime|financial|constants|vbmath|fileio)\./.exec(q);
    if (m) q = q.slice(m[0].length);
  }
  return q;
}

function lookupStatic(qn: string): { c?: unknown; def?: FnDef } | null {
  const q = normQn(qn);
  if (CONSTS.has(q)) return { c: CONSTS.get(q) };
  const d = REGISTRY.get(q);
  if (d) return { def: d };
  return null;
}

// ---------------------------------------------------------------- appels

export function indexValue(v: unknown, args: unknown[], env: Env): unknown {
  if (v === null || v === undefined) throw new VbError("Référence d'objet non définie (indexation de Nothing)");
  if (Array.isArray(v)) {
    let cur: unknown = v;
    for (const a of args) {
      if (!Array.isArray(cur)) throw new VbError("Trop d'indices pour le tableau");
      const i = Math.round(toNum(a, env.cul));
      if (i < 0 || i >= cur.length) throw new VbError("L'index se trouve en dehors des limites du tableau.");
      cur = cur[i];
    }
    return cur === undefined ? null : cur;
  }
  if (typeof v === 'string') {
    const i = Math.round(toNum(args[0], env.cul));
    if (i < 0 || i >= v.length) throw new VbError("L'index se trouve en dehors des limites de la chaîne.");
    return v[i];
  }
  if (v instanceof Uint8Array) return v[Math.round(toNum(args[0], env.cul))] ?? 0;
  if (v instanceof VbDict) {
    const k = VbDict.k(args[0]);
    return v.map.has(k) ? v.map.get(k) : null;
  }
  if (v instanceof VbList) return v.items[Math.round(toNum(args[0], env.cul))] ?? null;
  if (isFieldsCollection(v)) return (v as FieldsCollection).get(String(args[0]));
  throw new VbError(`Le type ${typeName(v)} ne peut pas être indexé`);
}

function checkArity(d: FnDef, n: number): void {
  if (n < d.min || n > d.max) throw new VbError(`Nombre d'arguments incorrect pour ${d.name}`);
}

function evalArgs(args: Node[], env: Env): unknown[] {
  const out = new Array<unknown>(args.length);
  for (let i = 0; i < args.length; i++) out[i] = evalNode(args[i], env);
  return out;
}

function invoke(d: FnDef, args: Node[], env: Env): unknown {
  checkArity(d, args.length);
  if (d.lazy) return d.lazy(args, env);
  return (d.impl as (a: unknown[], e: Env) => unknown)(evalArgs(args, env), env);
}

function evalCall(n: Extract<Node, { k: 'call' }>, env: Env): unknown {
  const callee = n.callee;
  if (callee.k === 'id') {
    const l = callee.l;
    if (env.userFns !== null) {
      if (env.locals !== null && env.locals.has(l)) return indexValue(env.locals.get(l), evalArgs(n.args, env), env);
      if (env.shared !== null && env.shared.has(l)) return indexValue(env.shared.get(l), evalArgs(n.args, env), env);
      const uf = env.userFns.get(l);
      if (uf) return uf.call(evalArgs(n.args, env), env);
    }
    let d = n.cache as FnDef | undefined;
    if (d === undefined) {
      d = REGISTRY.get(l);
      if (!d) throw new VbError(`La fonction « ${callee.name} » n'est pas définie`);
      n.cache = d;
    }
    return invoke(d, n.args, env);
  }
  if (callee.k === 'mem') {
    let c = n.cache as { def?: FnDef } | null | undefined;
    if (c === undefined) {
      const st = callee.qn ? lookupStatic(callee.qn) : null;
      c = st && st.def ? { def: st.def } : null;
      n.cache = c;
    }
    // un nom local (code) masque la classe statique
    if (c && c.def) {
      const root = callee.qn ? callee.qn.slice(0, callee.qn.indexOf('.')) : '';
      if (!(env.locals && env.locals.has(root)) && !(env.shared && env.shared.has(root))) return invoke(c.def, n.args, env);
    }
    const obj = evalNode(callee.obj, env);
    return callMethod(obj, callee.l, evalArgs(n.args, env), env);
  }
  // valeur indexée : Parameters!X.Value(0), tableau(i)…
  const v = evalNode(callee, env);
  return indexValue(v, evalArgs(n.args, env), env);
}

function evalId(n: Extract<Node, { k: 'id' }>, env: Env): unknown {
  const l = n.l;
  if (env.locals !== null) {
    const v = env.locals.get(l);
    if (v !== undefined || env.locals.has(l)) return v;
  }
  if (env.shared !== null) {
    const v = env.shared.get(l);
    if (v !== undefined || env.shared.has(l)) return v;
  }
  if (CONSTS.has(l)) return CONSTS.get(l);
  if (l === 'fields') {
    const row = env.row;
    const coll: FieldsCollection = {
      __fields: true,
      get: (name) => { const v = row ? ciGet(row, name) : undefined; return v === undefined ? null : v; },
      has: (name) => !!row && ciHas(row, name),
    };
    return coll;
  }
  if (env.userFns !== null) {
    const uf = env.userFns.get(l);
    if (uf) return uf.call([], env);
  }
  const d = REGISTRY.get(l);
  if (d && d.min === 0) return invoke(d, [], env);
  throw new VbError(`Le nom « ${n.name} » n'est pas déclaré`);
}

// ---------------------------------------------------------------- évaluation

export function evalNode(n: Node, env: Env): unknown {
  switch (n.k) {
    case 'lit': return n.v;
    case 'id': return evalId(n, env);
    case 'ref': return evalRef(n, env);
    case 'bin': {
      const op = n.op;
      if (op === 'andalso') return toBool(evalNode(n.l, env)) && toBool(evalNode(n.r, env));
      if (op === 'orelse') return toBool(evalNode(n.l, env)) || toBool(evalNode(n.r, env));
      const a = evalNode(n.l, env);
      if (op === 'and' || op === 'or') {
        // non court-circuité en VB ; ici tolérant : une erreur à droite est ignorée quand la gauche suffit
        let b: unknown;
        try {
          b = evalNode(n.r, env);
        } catch (e) {
          if (typeof a === 'boolean' && ((op === 'and' && !a) || (op === 'or' && a))) return a;
          throw e;
        }
        return logic(op, a, b);
      }
      return binop(op, a, evalNode(n.r, env), env);
    }
    case 'un': {
      const v = evalNode(n.x, env);
      switch (n.op) {
        case '-': return typeof v === 'number' ? -v : -toNum(v, env.cul);
        case '+': return typeof v === 'number' ? v : toNum(v, env.cul);
        default:
          if (typeof v === 'boolean') return !v;
          if (typeof v === 'number') return ~v;
          return !toBool(v);
      }
    }
    case 'call': return evalCall(n, env);
    case 'mem': {
      if (n.qn) {
        let st = n.cache as ReturnType<typeof lookupStatic> | undefined;
        if (st === undefined) { st = lookupStatic(n.qn); n.cache = st; }
        if (st) {
          const root = n.qn.slice(0, n.qn.indexOf('.'));
          if (!(env.locals && env.locals.has(root)) && !(env.shared && env.shared.has(root))) {
            if ('c' in st) return st.c;
            if (st.def && st.def.min === 0) return invoke(st.def, [], env);
          }
        }
      }
      return getProp(evalNode(n.obj, env), n.l, env);
    }
    case 'codecall': {
      const host = env.ctx.code;
      if (!host) throw new VbError('Aucun bloc <Code> n\'est disponible (Code.' + n.name + ')');
      return host.call(n.name, evalArgs(n.args, env) as never, env.ctx) as unknown;
    }
    case 'arr': return n.items.map((x) => evalNode(x, env));
    case 'new': return evalNew(n, env);
    default:
      throw new VbError('Nœud non pris en charge');
  }
}

function evalNew(n: Extract<Node, { k: 'new' }>, env: Env): unknown {
  const t = n.type;
  if (t === 'dictionary' || t === 'hashtable' || t === 'sorteddictionary' || t === 'sortedlist') return new VbDict(t);
  if (t === 'list' || t === 'arraylist' || t === 'collection' || t === 'hashset' || t === 'stack' || t === 'queue') {
    const l = new VbList(t);
    if (n.init) l.items = n.init.map((x) => evalNode(x, env));
    return l;
  }
  if (t === 'stringbuilder') {
    const sb = new VbStringBuilder();
    if (n.args.length && typeof evalNode(n.args[0], env) === 'string') sb.s = String(evalNode(n.args[0], env));
    return sb;
  }
  if (t === 'string' && n.args.length === 2) {
    return toStr(evalNode(n.args[0], env), env.cul).repeat(Math.max(0, toNum(evalNode(n.args[1], env), env.cul)));
  }
  if (t === 'string' || t === 'object' || t === 'integer' || t === 'double' || t === 'decimal' || t === 'boolean' || t === 'int32') {
    if (n.init) return n.init.map((x) => evalNode(x, env));
    const size = n.args.length ? toNum(evalNode(n.args[0], env), env.cul) : -1;
    return new Array(Math.max(0, size + 1)).fill(null);
  }
  if (t === 'datetime' || t === 'date') {
    const a = evalArgs(n.args, env).map((x) => toNum(x, env.cul));
    if (a.length >= 3) return new Date(a[0], a[1] - 1, a[2], a[3] ?? 0, a[4] ?? 0, a[5] ?? 0);
    return new Date(1, 0, 1);
  }
  throw new VbError(`Le type « ${n.type} » n'est pas pris en charge dans New`);
}

export function dateText(d: Date, env: Env): string {
  return dateToStr(d, env.cul);
}

export { valuesEqual };
