// Mini-interpréteur des blocs <Code> VB.NET courants (rapports Business Central / NAV).
// Fonctions Public/Shared, variables partagées, If/Select/For/While, tableaux, Dictionary…

import './builtins.ts';
import { getCulture } from './culture.ts';
import { makeEnv } from './env.ts';
import type { Env, UserFn } from './env.ts';
import { binop, evalNode } from './interp.ts';
import { lex } from './lexer.ts';
import { ParseError, Parser, toToks } from './parser.ts';
import type { Node, Tok } from './parser.ts';
import type { CodeHost, ExprContext, ExprValue } from './types.ts';
import { VbDict, VbError, VbList, compareValues, isFieldsCollection, sanitize, toBool, toInt, toNum, toStr } from './values.ts';
import { parseNumber } from './num.ts';

// ------------------------------------------------------------------ AST des instructions

interface CaseTest {
  kind: 'eq' | 'is' | 'range';
  op?: string;
  a: Node;
  b?: Node;
}

interface Decl {
  name: string;
  l: string;
  type: string;
  isArray: boolean;
  dims: Node[] | null;
  isNew: boolean;
  newArgs: Node[];
  init: Node | null;
}

type Stmt =
  | { t: 'dim'; decls: Decl[]; line: number }
  | { t: 'assign'; target: Node; op: string; value: Node; line: number }
  | { t: 'expr'; e: Node; line: number }
  | { t: 'if'; cond: Node; then: Stmt[]; elifs: { cond: Node; body: Stmt[] }[]; else: Stmt[] | null; line: number }
  | { t: 'select'; e: Node; cases: { tests: CaseTest[] | null; body: Stmt[] }[]; line: number }
  | { t: 'for'; v: string; from: Node; to: Node; step: Node | null; body: Stmt[]; line: number }
  | { t: 'foreach'; v: string; coll: Node; body: Stmt[]; line: number }
  | { t: 'while'; cond: Node; body: Stmt[]; line: number }
  | { t: 'do'; cond: Node | null; until: boolean; post: boolean; body: Stmt[]; line: number }
  | { t: 'return'; e: Node | null; line: number }
  | { t: 'exit'; what: string; line: number }
  | { t: 'continue'; line: number }
  | { t: 'throw'; e: Node | null; line: number };

interface ParamDecl {
  name: string;
  l: string;
  type: string;
  isArray: boolean;
  byRef: boolean;
  paramArray: boolean;
  optional: boolean;
  def: Node | null;
}

interface ProcDecl {
  name: string;
  isSub: boolean;
  isPrivate: boolean;
  params: ParamDecl[];
  returnType: string;
  body: Stmt[] | null;
  error: string | null;
}

interface ModuleVar {
  decl: Decl;
  isPrivate: boolean;
  isConst: boolean;
}

// ------------------------------------------------------------------ normalisation des jetons

const CONT_OPS = new Set(['+', '-', '*', '/', '\\', '^', '&', '=', '<', '>', '<=', '>=', '<>', ',', '(', '{', '.', '+=', '-=', '*=', '/=', '&=', '\\=', '^=', ':=', '<<', '>>']);
const CONT_WORDS = new Set(['and', 'or', 'andalso', 'orelse', 'xor', 'mod', 'like', 'is', 'isnot']);
const MODIFIERS = new Set([
  'public', 'private', 'friend', 'protected', 'shared', 'static', 'dim', 'const', 'readonly', 'overrides', 'overridable',
  'notoverridable', 'mustoverride', 'shadows', 'overloads', 'withevents', 'default', 'partial',
]);

function normalize(toks: Tok[]): Tok[] {
  const out: Tok[] = [];
  let depth = 0;
  for (let i = 0; i < toks.length; i++) {
    const t = toks[i];
    const prev = out[out.length - 1];
    if (t.t === 'ident' && t.l === 'rem' && (!prev || prev.t === 'nl')) {
      while (i + 1 < toks.length && toks[i + 1].t !== 'nl') i++;
      continue;
    }
    if (t.t === 'op') {
      if (t.l === '(' || t.l === '{') depth++;
      else if (t.l === ')' || t.l === '}') depth = Math.max(0, depth - 1);
    }
    if (t.t === 'nl') {
      if (depth > 0) continue;
      if (!prev || prev.t === 'nl') continue;
      if ((prev.t === 'op' && CONT_OPS.has(prev.l) && prev.l !== ')') || (prev.t === 'ident' && CONT_WORDS.has(prev.l))) continue;
    }
    out.push(t);
  }
  return out;
}

// ------------------------------------------------------------------ analyse des instructions

class CodeParser extends Parser {
  lineOf(t: Tok | undefined): number {
    if (!t) return 0;
    let n = 1;
    for (let i = 0; i < t.s && i < this.src.length; i++) if (this.src.charCodeAt(i) === 10) n++;
    return n;
  }

  atSep(): boolean {
    const t = this.peek();
    return !t || t.t === 'nl' || (t.t === 'op' && t.l === ':');
  }

  skipSeps(): void {
    for (;;) {
      const t = this.peek();
      if (t && (t.t === 'nl' || (t.t === 'op' && t.l === ':'))) this.i++;
      else return;
    }
  }

  /** Vrai si le jeton courant ferme un bloc (ou un terminateur de procédure). */
  atTerminator(terms: Set<string>): boolean {
    const t = this.peek();
    if (!t || t.t !== 'ident') return false;
    if (t.l === 'end') {
      const n = this.peek(1);
      const key = 'end ' + (n && n.t === 'ident' ? n.l : '');
      return terms.has(key) || key === 'end function' || key === 'end sub';
    }
    return terms.has(t.l);
  }

  parseType(): { name: string; isArray: boolean } {
    let name = '';
    const t = this.peek();
    if (!t || t.t !== 'ident') this.err('Nom de type attendu');
    for (;;) {
      const x = this.next();
      name = x.l;
      if (this.isOp('.') && this.peek(1)?.t === 'ident') { this.i++; continue; }
      break;
    }
    let isArray = false;
    if (this.isOp('(') && this.isWord('of', 1)) {
      let depth = 0;
      do {
        const x = this.next();
        if (x.t === 'op' && x.l === '(') depth++;
        else if (x.t === 'op' && x.l === ')') depth--;
      } while (depth > 0 && !this.atEnd());
    }
    while (this.isOp('(') && (this.isOp(')', 1) || this.isOp(',', 1))) {
      // type tableau  String()
      this.i++;
      while (!this.isOp(')')) this.next();
      this.i++;
      isArray = true;
    }
    return { name, isArray };
  }

  parseDecl(): Decl {
    const nt = this.next();
    if (nt.t !== 'ident') this.err('Nom de variable attendu', nt);
    const decl: Decl = { name: String(nt.v), l: nt.l, type: 'object', isArray: false, dims: null, isNew: false, newArgs: [], init: null };
    if (this.isOp('(')) {
      this.i++;
      if (this.isOp(')')) { this.i++; decl.isArray = true; }
      else {
        decl.dims = [];
        do decl.dims.push(this.parseExpr()); while (this.eatOp(','));
        this.expectOp(')');
        decl.isArray = true;
      }
    }
    if (this.eatWord('as')) {
      if (this.eatWord('new')) {
        decl.isNew = true;
        const ty = this.parseType();
        decl.type = ty.name;
        if (this.isOp('(')) {
          this.i++;
          decl.newArgs = this.parseArgs();
          this.expectOp(')');
        }
        if (this.isWord('from') && this.isOp('{', 1)) { this.i++; this.parsePostfix(); }
      } else {
        const ty = this.parseType();
        decl.type = ty.name;
        if (ty.isArray) decl.isArray = true;
      }
    }
    if (this.eatOp('=')) decl.init = this.parseExpr();
    return decl;
  }

  parseParams(): ParamDecl[] {
    const ps: ParamDecl[] = [];
    if (!this.isOp('(')) return ps;
    this.i++;
    if (this.eatOp(')')) return ps;
    for (;;) {
      const p: ParamDecl = { name: '', l: '', type: 'object', isArray: false, byRef: false, paramArray: false, optional: false, def: null };
      for (;;) {
        if (this.eatWord('byval')) continue;
        if (this.eatWord('byref')) { p.byRef = true; continue; }
        if (this.eatWord('paramarray')) { p.paramArray = true; continue; }
        if (this.eatWord('optional')) { p.optional = true; continue; }
        break;
      }
      const nt = this.next();
      if (nt.t !== 'ident') this.err('Nom de paramètre attendu', nt);
      p.name = String(nt.v);
      p.l = nt.l;
      if (this.isOp('(') && this.isOp(')', 1)) { this.i += 2; p.isArray = true; }
      if (this.eatWord('as')) {
        const ty = this.parseType();
        p.type = ty.name;
        if (ty.isArray) p.isArray = true;
      }
      if (this.eatOp('=')) p.def = this.parseExpr();
      ps.push(p);
      if (this.eatOp(',')) continue;
      this.expectOp(')');
      return ps;
    }
  }

  // --- blocs
  parseBlock(terms: Set<string>): Stmt[] {
    const out: Stmt[] = [];
    for (;;) {
      this.skipSeps();
      if (this.atEnd() || this.atTerminator(terms)) return out;
      out.push(this.parseStatement());
    }
  }

  expectEndStmt(): void {
    if (this.atSep() || this.isWord('else')) return;
    const t = this.peek()!;
    this.err(`Fin d'instruction attendue avant « ${this.src.slice(t.s, t.e)} »`, t);
  }

  expectEnd(what: string): void {
    if (this.isWord('end') && this.isWord(what, 1)) { this.i += 2; return; }
    this.err(`« End ${what[0].toUpperCase() + what.slice(1)} » attendu`);
  }

  parseStatement(): Stmt {
    const t = this.peek()!;
    const line = this.lineOf(t);
    if (t.t === 'ident') {
      switch (t.l) {
        case 'dim': case 'static': case 'const': {
          this.i++;
          while (this.peek()?.t === 'ident' && MODIFIERS.has(this.peek()!.l)) this.i++;
          const decls: Decl[] = [];
          do decls.push(this.parseDecl()); while (this.eatOp(','));
          // « Dim a, b As Integer » : le type s'applique aux déclarations sans type
          const last = decls[decls.length - 1];
          for (const d of decls) if (d.type === 'object' && last.type !== 'object' && d !== last) d.type = last.type;
          this.expectEndStmt();
          return { t: 'dim', decls, line };
        }
        case 'if': return this.parseIf(line);
        case 'select': return this.parseSelect(line);
        case 'for': return this.parseFor(line);
        case 'while': {
          this.i++;
          const cond = this.parseExpr();
          const body = this.parseBlock(new Set(['end while', 'wend']));
          if (this.isWord('wend')) this.i++;
          else this.expectEnd('while');
          return { t: 'while', cond, body, line };
        }
        case 'do': return this.parseDo(line);
        case 'return': {
          this.i++;
          const e = this.atSep() || this.isWord('else') ? null : this.parseExpr();
          this.expectEndStmt();
          return { t: 'return', e, line };
        }
        case 'exit': {
          this.i++;
          const w = this.next();
          return { t: 'exit', what: w.l, line };
        }
        case 'continue': {
          this.i++;
          this.next();
          return { t: 'continue', line };
        }
        case 'throw': {
          this.i++;
          const e = this.atSep() ? null : this.parseExpr();
          return { t: 'throw', e, line };
        }
        case 'call': this.i++; break;
        case 'try': case 'with': case 'using': case 'goto': case 'on': case 'redim': case 'erase': case 'stop': case 'resume':
          this.err(`Instruction « ${String(t.v)} » non prise en charge`, t);
          break;
        default:
      }
    }
    const target = this.parsePostfix();
    const nt = this.peek();
    if (nt && nt.t === 'op' && (nt.l === '=' || nt.l === '+=' || nt.l === '-=' || nt.l === '*=' || nt.l === '/=' || nt.l === '&=' || nt.l === '\\=' || nt.l === '^=')) {
      this.i++;
      const value = this.parseExpr();
      this.expectEndStmt();
      return { t: 'assign', target, op: nt.l, value, line };
    }
    this.expectEndStmt();
    return { t: 'expr', e: target, line };
  }

  parseIf(line: number): Stmt {
    this.i++; // if
    const cond = this.parseExpr();
    const hasThen = this.eatWord('then');
    if (hasThen && !this.atSep()) {
      // forme sur une ligne
      const thenB = this.parseInline();
      let elseB: Stmt[] | null = null;
      if (this.eatWord('else')) elseB = this.parseInline();
      return { t: 'if', cond, then: thenB, elifs: [], else: elseB, line };
    }
    const terms = new Set(['else', 'elseif', 'end if']);
    const thenB = this.parseBlock(terms);
    const elifs: { cond: Node; body: Stmt[] }[] = [];
    let elseB: Stmt[] | null = null;
    for (;;) {
      if (this.isWord('elseif')) {
        this.i++;
        const c = this.parseExpr();
        this.eatWord('then');
        elifs.push({ cond: c, body: this.parseBlock(terms) });
        continue;
      }
      if (this.isWord('else')) {
        this.i++;
        if (this.isWord('if')) {
          // « Else If » : traité comme ElseIf quand la ligne se termine par Then
          this.i++;
          const c = this.parseExpr();
          this.eatWord('then');
          elifs.push({ cond: c, body: this.parseBlock(terms) });
          continue;
        }
        elseB = this.parseBlock(terms);
        continue;
      }
      break;
    }
    this.expectEnd('if');
    return { t: 'if', cond, then: thenB, elifs, else: elseB, line };
  }

  parseInline(): Stmt[] {
    const out: Stmt[] = [];
    for (;;) {
      if (this.atEnd() || this.isWord('else')) return out;
      const t = this.peek()!;
      if (t.t === 'nl') return out;
      if (t.t === 'op' && t.l === ':') { this.i++; continue; }
      out.push(this.parseStatement());
    }
  }

  parseSelect(line: number): Stmt {
    this.i++; // select
    this.eatWord('case');
    const e = this.parseExpr();
    this.skipSeps();
    const cases: { tests: CaseTest[] | null; body: Stmt[] }[] = [];
    const terms = new Set(['case', 'end select']);
    while (this.isWord('case')) {
      this.i++;
      let tests: CaseTest[] | null = null;
      if (this.isWord('else')) this.i++;
      else {
        tests = [];
        do {
          if (this.isWord('is')) {
            this.i++;
            const op = this.next();
            if (op.t !== 'op') this.err("Opérateur de comparaison attendu après « Is »", op);
            tests.push({ kind: 'is', op: op.l, a: this.parseShiftLevel() });
          } else {
            const a = this.parseShiftLevel();
            if (this.eatWord('to')) tests.push({ kind: 'range', a, b: this.parseShiftLevel() });
            else tests.push({ kind: 'eq', a });
          }
        } while (this.eatOp(','));
      }
      cases.push({ tests, body: this.parseBlock(terms) });
    }
    this.expectEnd('select');
    return { t: 'select', e, cases, line };
  }

  /** Expression sans opérateurs de comparaison de niveau supérieur (valeurs de Case). */
  parseShiftLevel(): Node {
    return this.parseExpr();
  }

  parseFor(line: number): Stmt {
    this.i++; // for
    if (this.eatWord('each')) {
      const v = this.next();
      if (v.t !== 'ident') this.err('Variable de boucle attendue', v);
      if (this.eatWord('as')) this.parseType();
      if (!this.eatWord('in')) this.err("« In » attendu");
      const coll = this.parseExpr();
      const body = this.parseBlock(new Set(['next']));
      this.skipNext();
      return { t: 'foreach', v: v.l, coll, body, line };
    }
    const v = this.next();
    if (v.t !== 'ident') this.err('Variable de boucle attendue', v);
    if (this.eatWord('as')) this.parseType();
    this.expectOp('=');
    const from = this.parseExpr();
    if (!this.eatWord('to')) this.err("« To » attendu");
    const to = this.parseExpr();
    const step = this.eatWord('step') ? this.parseExpr() : null;
    const body = this.parseBlock(new Set(['next']));
    this.skipNext();
    return { t: 'for', v: v.l, from, to, step, body, line };
  }

  skipNext(): void {
    if (!this.eatWord('next')) this.err("« Next » attendu");
    while (!this.atSep() && !this.atEnd()) this.i++;
  }

  parseDo(line: number): Stmt {
    this.i++; // do
    let cond: Node | null = null;
    let until = false;
    let post = false;
    if (this.isWord('while') || this.isWord('until')) {
      until = this.next().l === 'until';
      cond = this.parseExpr();
    }
    const body = this.parseBlock(new Set(['loop']));
    if (!this.eatWord('loop')) this.err("« Loop » attendu");
    if (!cond && (this.isWord('while') || this.isWord('until'))) {
      until = this.next().l === 'until';
      cond = this.parseExpr();
      post = true;
    }
    return { t: 'do', cond, until, post, body, line };
  }
}

// ------------------------------------------------------------------ valeurs par défaut / coercition

const INT_TYPES = new Set(['integer', 'int32', 'long', 'int64', 'short', 'int16', 'byte', 'uinteger', 'ulong', 'ushort', 'sbyte']);
const NUM_TYPES = new Set(['double', 'decimal', 'single']);

function defaultOf(type: string): unknown {
  if (INT_TYPES.has(type) || NUM_TYPES.has(type)) return 0;
  if (type === 'boolean') return false;
  return null;
}

function coerce(type: string, v: unknown, env: Env): unknown {
  if (v === null || v === undefined) return INT_TYPES.has(type) || NUM_TYPES.has(type) ? 0 : v;
  if (INT_TYPES.has(type)) {
    if (typeof v === 'number') return Math.round(v) === v ? v : toInt(v, env.cul);
    if (typeof v === 'string') { const n = parseNumber(v, env.cul); return n === null ? v : toInt(n, env.cul); }
    if (typeof v === 'boolean') return v ? -1 : 0;
    return v;
  }
  if (NUM_TYPES.has(type)) {
    if (typeof v === 'number') return v;
    if (typeof v === 'string') { const n = parseNumber(v, env.cul); return n === null ? v : n; }
    if (typeof v === 'boolean') return v ? -1 : 0;
    return v;
  }
  if (type === 'string') {
    if (typeof v === 'string') return v;
    if (typeof v === 'number' || typeof v === 'boolean' || v instanceof Date) return toStr(v, env.cul);
    return v;
  }
  if (type === 'boolean') {
    if (typeof v === 'boolean') return v;
    try { return toBool(v); } catch { return v; }
  }
  return v;
}

function makeArray(dims: number[]): unknown[] {
  const n = dims[0] + 1;
  if (dims.length === 1) return new Array(n).fill(null);
  const out: unknown[] = [];
  for (let i = 0; i < n; i++) out.push(makeArray(dims.slice(1)));
  return out;
}

// ------------------------------------------------------------------ exécution

const MAX_STEPS = 400000;
const MAX_DEPTH = 64;

const NORMAL = 0;
const RETURN = 1;
const BREAK = 2;
const CONTINUE = 3;

function tick(env: Env): void {
  if (env.steps && --env.steps.n < 0) throw new VbError('Budget d\'instructions dépassé (boucle infinie probable)');
}

function evalDecl(d: Decl, env: Env): unknown {
  let v: unknown;
  if (d.isNew) {
    v = evalNode({ k: 'new', type: d.type, args: d.newArgs, init: null, s: 0, e: 0 }, env);
  } else if (d.dims) {
    v = makeArray(d.dims.map((x) => Math.round(toNum(evalNode(x, env), env.cul))));
  } else if (d.init) {
    v = evalNode(d.init, env);
    if (d.isArray && !Array.isArray(v) && v !== null) v = [v];
    if (!Array.isArray(v)) v = coerce(d.type, v, env);
  } else v = d.isArray ? null : defaultOf(d.type);
  return v;
}

function setVar(l: string, v: unknown, env: Env): void {
  if (env.locals && env.locals.has(l)) {
    const ty = env.ltypes?.get(l);
    env.locals.set(l, ty ? coerce(ty, v, env) : v);
    return;
  }
  if (l === env.fnName && env.ret) {
    env.ret.v = v;
    env.ret.set = true;
    return;
  }
  if (env.shared && env.shared.has(l)) {
    const ty = env.stypes?.get(l);
    env.shared.set(l, ty ? coerce(ty, v, env) : v);
    return;
  }
  // variable non déclarée : locale implicite (tolérant)
  env.locals?.set(l, v);
}

function getVarForCompound(l: string, env: Env): unknown {
  if (env.locals && env.locals.has(l)) return env.locals.get(l);
  if (env.shared && env.shared.has(l)) return env.shared.get(l);
  if (l === env.fnName && env.ret) return env.ret.v;
  return null;
}

function assignTo(target: Node, op: string, value: Node, env: Env): void {
  const rhs = evalNode(value, env);
  const compound = op === '=' ? null : op.slice(0, -1);
  if (target.k === 'id') {
    const v = compound ? binop(compound, getVarForCompound(target.l, env), rhs, env) : rhs;
    setVar(target.l, v, env);
    return;
  }
  if (target.k === 'call' && target.callee.k === 'id') {
    const l = target.callee.l;
    const arr = getVarForCompound(l, env);
    if (arr instanceof VbDict) {
      arr.map.set(VbDict.k(evalNode(target.args[0], env)), rhs);
      return;
    }
    if (!Array.isArray(arr)) throw new VbError(`« ${target.callee.name} » n'est pas un tableau`);
    let cur: unknown[] = arr;
    const idx = target.args.map((a) => Math.round(toNum(evalNode(a, env), env.cul)));
    for (let k = 0; k < idx.length - 1; k++) {
      const nx = cur[idx[k]];
      if (!Array.isArray(nx)) throw new VbError("Trop d'indices pour le tableau");
      cur = nx;
    }
    const last = idx[idx.length - 1];
    if (last < 0 || last >= cur.length) throw new VbError("L'index se trouve en dehors des limites du tableau.");
    cur[last] = compound ? binop(compound, cur[last], rhs, env) : rhs;
    return;
  }
  throw new VbError('Cette cible d\'affectation n\'est pas prise en charge');
}

function matchCase(t: CaseTest, v: unknown, env: Env): boolean {
  const a = evalNode(t.a, env);
  if (t.kind === 'eq') return compareValues(v, a, env.cul) === 0;
  if (t.kind === 'range') {
    const b = evalNode(t.b as Node, env);
    return compareValues(v, a, env.cul) >= 0 && compareValues(v, b, env.cul) <= 0;
  }
  return toBool(binop(t.op as string, v, a, env));
}

function execBlock(stmts: Stmt[], env: Env): number {
  for (const s of stmts) {
    const r = exec(s, env);
    if (r !== NORMAL) return r;
  }
  return NORMAL;
}

function exec(s: Stmt, env: Env): number {
  tick(env);
  switch (s.t) {
    case 'dim': {
      const locals = env.locals as Map<string, unknown>;
      for (const d of s.decls) {
        locals.set(d.l, evalDecl(d, env));
        env.ltypes?.set(d.l, d.isArray ? 'object' : d.type);
      }
      return NORMAL;
    }
    case 'assign': assignTo(s.target, s.op, s.value, env); return NORMAL;
    case 'expr': evalNode(s.e, env); return NORMAL;
    case 'if': {
      if (toBool(evalNode(s.cond, env))) return execBlock(s.then, env);
      for (const ei of s.elifs) if (toBool(evalNode(ei.cond, env))) return execBlock(ei.body, env);
      return s.else ? execBlock(s.else, env) : NORMAL;
    }
    case 'select': {
      const v = evalNode(s.e, env);
      for (const c of s.cases) {
        if (c.tests === null || c.tests.some((t) => matchCase(t, v, env))) return execBlock(c.body, env);
      }
      return NORMAL;
    }
    case 'for': {
      const from = toNum(evalNode(s.from, env), env.cul);
      const to = toNum(evalNode(s.to, env), env.cul);
      const step = s.step ? toNum(evalNode(s.step, env), env.cul) : 1;
      if (step === 0) throw new VbError('Le pas de la boucle For ne peut pas être zéro');
      for (let i = from; step > 0 ? i <= to : i >= to; i += step) {
        tick(env);
        setVar(s.v, i, env);
        const r = execBlock(s.body, env);
        if (r === RETURN) return r;
        if (r === BREAK) break;
      }
      return NORMAL;
    }
    case 'foreach': {
      const coll = evalNode(s.coll, env);
      let items: unknown[] = [];
      if (Array.isArray(coll)) items = coll;
      else if (coll instanceof VbList) items = coll.items.slice();
      else if (coll instanceof VbDict) items = [...coll.keys.values()];
      else if (typeof coll === 'string') items = [...coll];
      else if (coll !== null && coll !== undefined && !isFieldsCollection(coll)) throw new VbError('For Each : collection attendue');
      for (const it of items) {
        tick(env);
        env.locals?.set(s.v, it);
        const r = execBlock(s.body, env);
        if (r === RETURN) return r;
        if (r === BREAK) break;
      }
      return NORMAL;
    }
    case 'while': {
      while (toBool(evalNode(s.cond, env))) {
        tick(env);
        const r = execBlock(s.body, env);
        if (r === RETURN) return r;
        if (r === BREAK) break;
      }
      return NORMAL;
    }
    case 'do': {
      const test = (): boolean => {
        if (!s.cond) return true;
        const c = toBool(evalNode(s.cond, env));
        return s.until ? !c : c;
      };
      if (!s.post && !test()) return NORMAL;
      do {
        tick(env);
        const r = execBlock(s.body, env);
        if (r === RETURN) return r;
        if (r === BREAK) break;
      } while (test());
      return NORMAL;
    }
    case 'return':
      if (env.ret) {
        env.ret.v = s.e ? evalNode(s.e, env) : env.ret.v;
        env.ret.set = true;
      }
      return RETURN;
    case 'exit': return s.what === 'function' || s.what === 'sub' ? RETURN : BREAK;
    case 'continue': return CONTINUE;
    case 'throw': throw new VbError(s.e ? toStr(evalNode(s.e, env), env.cul) : 'Exception levée par le code');
  }
}

// ------------------------------------------------------------------ hôte

export interface CodeFunctionInfo {
  name: string;
  params: string[];
  paramTypes: string[];
  isSub: boolean;
}

export interface CodeHostEx extends CodeHost {
  functions: { name: string; params: string[] }[];
  /** Détail des fonctions (types de paramètres) pour l'outillage. */
  functionInfos: CodeFunctionInfo[];
  /** Fonctions dont le corps n'a pas pu être chargé (construct non pris en charge). */
  unsupported: { name: string; reason: string }[];
  /** Erreurs de chargement globales. */
  errors: string[];
  reset(): void;
}

function parseModule(code: string): { procs: ProcDecl[]; vars: ModuleVar[]; errors: string[] } {
  const procs: ProcDecl[] = [];
  const vars: ModuleVar[] = [];
  const errors: string[] = [];
  const raw = lex(code);
  const toks = normalize(toToks(code, raw, true));
  const p: CodeParser = new CodeParser(code, toks);
  const PROC_END = new Set(['end function', 'end sub']);
  while (!p.atEnd()) {
    p.skipSeps();
    if (p.atEnd()) break;
    const t = p.peek()!;
    try {
      if (t.t !== 'ident') p.err('Instruction inattendue au niveau du module', t);
      const mods: string[] = [];
      while (p.peek()?.t === 'ident' && MODIFIERS.has(p.peek()!.l)) mods.push(p.next().l);
      const kw = p.peek();
      if (!kw || kw.t !== 'ident') p.err('Déclaration attendue');
      if (kw.l === 'imports' || kw.l === 'option') { while (!p.atSep() && !p.atEnd()) p.i++; continue; }
      if (kw.l === 'class' || kw.l === 'module' || kw.l === 'namespace') { while (!p.atSep() && !p.atEnd()) p.i++; continue; }
      if (kw.l === 'end' && p.isWord('class', 1)) { p.i += 2; continue; }
      if (kw.l === 'end' && (p.isWord('module', 1) || p.isWord('namespace', 1))) { p.i += 2; continue; }
      if (kw.l === 'function' || kw.l === 'sub') {
        p.i++;
        const nt = p.next();
        if (nt.t !== 'ident') p.err('Nom de procédure attendu', nt);
        const proc: ProcDecl = {
          name: String(nt.v), isSub: kw.l === 'sub', isPrivate: mods.includes('private'), params: [], returnType: 'object', body: null, error: null,
        };
        procs.push(proc);
        try {
          proc.params = p.parseParams();
          if (p.eatWord('as')) proc.returnType = p.parseType().name;
          proc.body = p.parseBlock(PROC_END);
          if (!(p.isWord('end') && (p.isWord('function', 1) || p.isWord('sub', 1)))) p.err(`« End ${kw.l === 'sub' ? 'Sub' : 'Function'} » attendu`);
          p.i += 2;
        } catch (e) {
          if (!(e instanceof ParseError)) throw e;
          proc.body = null;
          proc.error = e.message;
          // resynchronisation : saute jusqu'à « End Function/Sub »
          while (!p.atEnd() && !(p.isWord('end') && (p.isWord('function', 1) || p.isWord('sub', 1)))) p.i++;
          if (!p.atEnd()) p.i += 2;
        }
        continue;
      }
      // variable de module
      if (mods.length === 0 && kw.l !== 'dim') p.err(`Déclaration non reconnue : « ${String(kw.v)} »`, kw);
      const isPrivate = mods.includes('private');
      const isConst = mods.includes('const');
      const decls: Decl[] = [];
      do decls.push(p.parseDecl()); while (p.eatOp(','));
      const lastD = decls[decls.length - 1];
      for (const d of decls) {
        if (d.type === 'object' && lastD.type !== 'object' && d !== lastD) d.type = lastD.type;
        vars.push({ decl: d, isPrivate, isConst });
      }
      p.expectEndStmt();
    } catch (e) {
      if (!(e instanceof ParseError)) throw e;
      errors.push(e.message);
      while (!p.atEnd() && !p.atSep()) p.i++;
    }
  }
  return { procs, vars, errors };
}

function paramNames(ps: ParamDecl[]): string[] {
  return ps.map((x) => x.name);
}

/** Crée un hôte pour les fonctions du bloc <Code> d'un rapport. */
export function createCodeHost(vbCode: string | null | undefined): CodeHostEx {
  const code = vbCode ?? '';
  const { procs, vars, errors } = parseModule(code);
  const shared = new Map<string, unknown>();
  const stypes = new Map<string, string>();
  const fns = new Map<string, UserFn>();
  const unsupported: { name: string; reason: string }[] = [];
  const baseCtx: ExprContext = {};

  const initEnv = (ctx: ExprContext): Env => {
    const env = makeEnv(ctx, getCulture(ctx.culture));
    env.shared = shared;
    env.stypes = stypes;
    env.userFns = fns;
    env.locals = new Map();
    env.ltypes = new Map();
    env.steps = { n: MAX_STEPS };
    return env;
  };

  const bindArgs = (proc: ProcDecl, args: unknown[], env: Env): void => {
    const locals = env.locals as Map<string, unknown>;
    proc.params.forEach((p, i) => {
      let v: unknown;
      if (p.paramArray) v = args.length === i + 1 && Array.isArray(args[i]) ? args[i] : args.slice(i);
      else if (i < args.length && args[i] !== undefined) v = p.isArray ? args[i] : coerce(p.type, args[i], env);
      else if (p.def) v = evalNode(p.def, env);
      else v = defaultOf(p.type);
      locals.set(p.l, v);
      env.ltypes?.set(p.l, p.isArray ? 'object' : p.type);
    });
  };

  for (const proc of procs) {
    const l = proc.name.toLowerCase();
    if (proc.body === null) {
      unsupported.push({ name: proc.name, reason: proc.error ?? 'Corps non pris en charge' });
    }
    const fn: UserFn = {
      name: proc.name,
      params: proc.params.map((p) => ({ name: p.name, type: p.type, paramArray: p.paramArray, optional: p.optional })),
      isSub: proc.isSub,
      returnType: proc.returnType,
      call(args, env) {
        if (proc.body === null) throw new VbError(`Code.${proc.name} : construction non prise en charge (${proc.error ?? 'inconnue'})`);
        if (env.depth >= MAX_DEPTH) throw new VbError('Profondeur de récursion maximale dépassée');
        const child: Env = { ...env, locals: new Map(), ltypes: new Map(), depth: env.depth + 1, fnName: l, ret: { v: proc.isSub ? null : defaultOf(proc.returnType), set: false } };
        bindArgs(proc, args, child);
        execBlock(proc.body, child);
        const r = (child.ret as { v: unknown }).v;
        return proc.isSub ? null : coerce(proc.returnType, r, env);
      },
    };
    fns.set(l, fn);
  }

  const runInit = (): void => {
    shared.clear();
    stypes.clear();
    const env = initEnv(baseCtx);
    env.locals = shared; // les déclarations de module écrivent directement dans l'espace partagé
    env.ltypes = stypes;
    for (const mv of vars) {
      try {
        shared.set(mv.decl.l, evalDecl(mv.decl, env));
      } catch (e) {
        shared.set(mv.decl.l, defaultOf(mv.decl.type));
        errors.push(`Initialisation de ${mv.decl.name} : ${e instanceof Error ? e.message : String(e)}`);
      }
      stypes.set(mv.decl.l, mv.decl.isArray ? 'object' : mv.decl.type);
    }
  };
  runInit();

  const publicProcs = procs.filter((x) => !x.isPrivate);

  return {
    functions: publicProcs.map((x) => ({ name: x.name, params: paramNames(x.params) })),
    functionInfos: publicProcs.map((x) => ({ name: x.name, params: paramNames(x.params), paramTypes: x.params.map((q) => (q.isArray ? q.type + '()' : q.type)), isSub: x.isSub })),
    unsupported,
    errors,
    reset: runInit,
    call(name: string, args: ExprValue[], ctx?: ExprContext): ExprValue {
      const l = name.toLowerCase();
      const fn = fns.get(l);
      const env = initEnv(ctx ?? baseCtx);
      if (!fn) {
        if (shared.has(l) && args.length === 0) return sanitize(shared.get(l));
        throw new VbError(`La fonction Code.${name} n'est pas définie dans le bloc <Code> du rapport`);
      }
      return sanitize(fn.call(args as unknown[], env));
    },
  };
}
