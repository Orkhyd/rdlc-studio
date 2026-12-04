// Analyse syntaxique des expressions VB (précédence VB exacte) -> AST.

import { lex } from './lexer.ts';
import type { RawTok } from './lexer.ts';

export class ParseError extends Error {
  start: number;
  end: number;
  constructor(message: string, start: number, end: number) {
    super(message);
    this.name = 'ParseError';
    this.start = start;
    this.end = end;
  }
}

export type RefRoot = 'fields' | 'parameters' | 'globals' | 'user' | 'reportitems' | 'variables' | 'datasets';

interface Base {
  s: number;
  e: number;
}

export type Node =
  | (Base & { k: 'lit'; v: unknown })
  | (Base & { k: 'id'; name: string; l: string })
  | (Base & { k: 'mem'; obj: Node; name: string; l: string; qn: string | null; cache?: unknown })
  | (Base & { k: 'call'; callee: Node; args: Node[]; cache?: unknown })
  | (Base & { k: 'bin'; op: string; l: Node; r: Node })
  | (Base & { k: 'un'; op: string; x: Node })
  | (Base & { k: 'arr'; items: Node[] })
  | (Base & { k: 'new'; type: string; args: Node[]; init: Node[] | null })
  | (Base & { k: 'ref'; root: RefRoot; name: string | null; nameExpr: Node | null; prop: string | null })
  | (Base & { k: 'codecall'; name: string; args: Node[]; paren: boolean });

const ROOTS: Record<string, RefRoot> = {
  fields: 'fields', parameters: 'parameters', globals: 'globals', user: 'user',
  reportitems: 'reportitems', variables: 'variables', datasets: 'datasets',
};

/** Mots qui ne peuvent pas être des opérandes (opérateurs et mots-clés de structure). */
const RESERVED = new Set([
  'and', 'or', 'xor', 'andalso', 'orelse', 'mod', 'is', 'isnot', 'like', 'then', 'else', 'elseif', 'to', 'in', 'step', 'end', 'next', 'as',
]);

const CMP_OPS = new Set(['=', '<>', '<', '>', '<=', '>=']);

export interface Tok extends RawTok {
  /** Texte en minuscules pour les identifiants / opérateurs. */
  l: string;
}

export function toToks(src: string, raw: RawTok[], keepNl = false): Tok[] {
  const out: Tok[] = [];
  for (const r of raw) {
    if (r.t === 'ws' || r.t === 'comment') continue;
    if (r.t === 'nl' && !keepNl) continue;
    const l = r.t === 'ident' ? String(r.v).toLowerCase() : r.t === 'op' ? String(r.v) : '';
    out.push({ ...r, l });
  }
  void src;
  return out;
}

export class Parser {
  src: string;
  toks: Tok[];
  i = 0;
  constructor(src: string, toks: Tok[]) {
    this.src = src;
    this.toks = toks;
  }

  // ------------------------------------------------------------- utilitaires
  peek(o = 0): Tok | undefined {
    return this.toks[this.i + o];
  }
  next(): Tok {
    const t = this.toks[this.i++];
    if (!t) throw new ParseError("Fin d'expression inattendue", this.src.length, this.src.length);
    return t;
  }
  atEnd(): boolean {
    return this.i >= this.toks.length;
  }
  isOp(v: string, o = 0): boolean {
    const t = this.toks[this.i + o];
    return t !== undefined && t.t === 'op' && t.v === v;
  }
  isWord(w: string, o = 0): boolean {
    const t = this.toks[this.i + o];
    return t !== undefined && t.t === 'ident' && t.l === w;
  }
  eatOp(v: string): boolean {
    if (this.isOp(v)) { this.i++; return true; }
    return false;
  }
  eatWord(w: string): boolean {
    if (this.isWord(w)) { this.i++; return true; }
    return false;
  }
  expectOp(v: string, what?: string): Tok {
    const t = this.toks[this.i];
    if (!t || t.t !== 'op' || t.v !== v) {
      if (!t) throw new ParseError(`${what ?? `'${v}'`} attendu`, this.src.length, this.src.length);
      throw new ParseError(`${what ?? `'${v}'`} attendu`, t.s, t.e);
    }
    this.i++;
    return t;
  }
  err(msg: string, t?: Tok): never {
    const tk = t ?? this.toks[this.i];
    if (!tk) throw new ParseError(msg, this.src.length, this.src.length);
    throw new ParseError(msg, tk.s, tk.e);
  }
  prevEnd(): number {
    const p = this.toks[this.i - 1];
    return p ? p.e : 0;
  }

  // ------------------------------------------------------------- expressions
  parseExpr(): Node {
    return this.parseOr();
  }

  private parseOr(): Node {
    let l = this.parseAnd();
    for (;;) {
      const t = this.peek();
      if (t && t.t === 'ident' && (t.l === 'or' || t.l === 'orelse' || t.l === 'xor')) {
        this.i++;
        const r = this.parseAnd();
        l = { k: 'bin', op: t.l, l, r, s: l.s, e: r.e };
      } else return l;
    }
  }

  private parseAnd(): Node {
    let l = this.parseNot();
    for (;;) {
      const t = this.peek();
      if (t && t.t === 'ident' && (t.l === 'and' || t.l === 'andalso')) {
        this.i++;
        const r = this.parseNot();
        l = { k: 'bin', op: t.l, l, r, s: l.s, e: r.e };
      } else return l;
    }
  }

  private parseNot(): Node {
    const t = this.peek();
    if (t && t.t === 'ident' && t.l === 'not') {
      this.i++;
      const x = this.parseNot();
      return { k: 'un', op: 'not', x, s: t.s, e: x.e };
    }
    return this.parseCmp();
  }

  private parseCmp(): Node {
    let l = this.parseShift();
    for (;;) {
      const t = this.peek();
      if (!t) return l;
      let op: string | null = null;
      if (t.t === 'op' && CMP_OPS.has(t.l)) op = t.l;
      else if (t.t === 'ident' && (t.l === 'like' || t.l === 'is' || t.l === 'isnot')) op = t.l;
      if (!op) return l;
      this.i++;
      let opName = op;
      if (op === 'is' && this.isWord('not')) { this.i++; opName = 'isnot'; }
      const r = this.parseShift();
      l = { k: 'bin', op: opName, l, r, s: l.s, e: r.e };
    }
  }

  private parseShift(): Node {
    let l = this.parseConcat();
    for (;;) {
      const t = this.peek();
      if (t && t.t === 'op' && (t.l === '<<' || t.l === '>>')) {
        this.i++;
        const r = this.parseConcat();
        l = { k: 'bin', op: t.l, l, r, s: l.s, e: r.e };
      } else return l;
    }
  }

  private parseConcat(): Node {
    let l = this.parseAdd();
    for (;;) {
      const t = this.peek();
      if (t && t.t === 'op' && t.l === '&') {
        this.i++;
        const r = this.parseAdd();
        l = { k: 'bin', op: '&', l, r, s: l.s, e: r.e };
      } else return l;
    }
  }

  private parseAdd(): Node {
    let l = this.parseMod();
    for (;;) {
      const t = this.peek();
      if (t && t.t === 'op' && (t.l === '+' || t.l === '-')) {
        this.i++;
        const r = this.parseMod();
        l = { k: 'bin', op: t.l, l, r, s: l.s, e: r.e };
      } else return l;
    }
  }

  private parseMod(): Node {
    let l = this.parseIdiv();
    for (;;) {
      const t = this.peek();
      if (t && t.t === 'ident' && t.l === 'mod') {
        this.i++;
        const r = this.parseIdiv();
        l = { k: 'bin', op: 'mod', l, r, s: l.s, e: r.e };
      } else return l;
    }
  }

  private parseIdiv(): Node {
    let l = this.parseMul();
    for (;;) {
      const t = this.peek();
      if (t && t.t === 'op' && t.l === '\\') {
        this.i++;
        const r = this.parseMul();
        l = { k: 'bin', op: '\\', l, r, s: l.s, e: r.e };
      } else return l;
    }
  }

  private parseMul(): Node {
    let l = this.parseUnary();
    for (;;) {
      const t = this.peek();
      if (t && t.t === 'op' && (t.l === '*' || t.l === '/')) {
        this.i++;
        const r = this.parseUnary();
        l = { k: 'bin', op: t.l, l, r, s: l.s, e: r.e };
      } else return l;
    }
  }

  private parseUnary(): Node {
    const t = this.peek();
    if (t && t.t === 'op' && (t.l === '-' || t.l === '+')) {
      this.i++;
      const x = this.parseUnary();
      if (t.l === '-' && x.k === 'lit' && typeof x.v === 'number') return { k: 'lit', v: -x.v, s: t.s, e: x.e };
      return { k: 'un', op: t.l, x, s: t.s, e: x.e };
    }
    if (t && t.t === 'ident' && t.l === 'not') {
      this.i++;
      const x = this.parseCmp();
      return { k: 'un', op: 'not', x, s: t.s, e: x.e };
    }
    return this.parseExp();
  }

  private parseExp(): Node {
    let l = this.parsePostfix();
    for (;;) {
      const t = this.peek();
      if (t && t.t === 'op' && t.l === '^') {
        this.i++;
        // l'exposant peut porter un signe : 2 ^ -1
        let r: Node;
        const u = this.peek();
        if (u && u.t === 'op' && (u.l === '-' || u.l === '+')) {
          this.i++;
          const x = this.parsePostfix();
          r = { k: 'un', op: u.l, x, s: u.s, e: x.e };
        } else r = this.parsePostfix();
        l = { k: 'bin', op: '^', l, r, s: l.s, e: r.e };
      } else return l;
    }
  }

  /** Primaire + suffixes `.x`, `!x`, `(args)`. */
  parsePostfix(): Node {
    let n = this.parsePrimary();
    for (;;) {
      const t = this.peek();
      if (!t) return n;
      if (t.t === 'op') {
        if (t.l === '.') {
          const nt = this.peek(1);
          if (!nt || nt.t !== 'ident') {
            this.i++;
            this.err('Nom de membre attendu après « . »', nt);
          }
          this.i += 2;
          n = this.mkMem(n, String(nt.v), nt.e);
          continue;
        }
        if (t.l === '!') {
          const nt = this.peek(1);
          if (!nt || nt.t !== 'ident') {
            this.i++;
            this.err('Nom attendu après « ! »', nt);
          }
          this.i += 2;
          n = this.mkBang(n, String(nt.v), nt.e);
          continue;
        }
        if (t.l === '(') {
          this.i++;
          const args = this.parseArgs();
          const close = this.expectOp(')', "')' attendu");
          n = this.mkCall(n, args, close.e);
          continue;
        }
      }
      return n;
    }
  }

  parseArgs(): Node[] {
    const args: Node[] = [];
    if (this.isOp(')')) return args;
    for (;;) {
      // argument nommé  nom := valeur
      if (this.peek()?.t === 'ident' && this.isOp(':=', 1)) this.i += 2;
      if (this.isOp(',')) {
        // argument omis
        args.push({ k: 'lit', v: undefined, s: this.peek()!.s, e: this.peek()!.s });
        this.i++;
        continue;
      }
      args.push(this.parseExpr());
      if (this.eatOp(',')) {
        if (this.isOp(')')) args.push({ k: 'lit', v: undefined, s: this.prevEnd(), e: this.prevEnd() });
        continue;
      }
      return args;
    }
  }

  private parsePrimary(): Node {
    const t = this.peek();
    if (!t) this.err("Expression incomplète : opérande attendu");
    switch (t.t) {
      case 'number':
        this.i++;
        return { k: 'lit', v: t.v, s: t.s, e: t.e };
      case 'string':
        this.i++;
        if (t.err) throw new ParseError(t.err, t.s, t.e);
        return { k: 'lit', v: t.v, s: t.s, e: t.e };
      case 'char':
        this.i++;
        return { k: 'lit', v: t.v, s: t.s, e: t.e };
      case 'date':
        this.i++;
        return { k: 'lit', v: t.v, s: t.s, e: t.e };
      case 'error':
        throw new ParseError(t.err ?? 'Caractère invalide', t.s, t.e);
      case 'op': {
        if (t.l === '(') {
          this.i++;
          const x = this.parseExpr();
          this.expectOp(')', "')' attendu");
          return x.k === 'lit' || x.k === 'id' ? x : { ...x, s: t.s, e: this.prevEnd() };
        }
        if (t.l === '{') {
          this.i++;
          const items: Node[] = [];
          if (!this.isOp('}')) {
            do items.push(this.parseExpr()); while (this.eatOp(','));
          }
          const c = this.expectOp('}', "'}' attendu");
          return { k: 'arr', items, s: t.s, e: c.e };
        }
        if (t.l === '.') {
          // « .Membre » (bloc With) non supporté
          this.err('Opérande attendu');
        }
        this.err(`Opérande attendu avant « ${t.l} »`);
        break;
      }
      case 'ident': {
        const l = t.l;
        if (l === 'true') { this.i++; return { k: 'lit', v: true, s: t.s, e: t.e }; }
        if (l === 'false') { this.i++; return { k: 'lit', v: false, s: t.s, e: t.e }; }
        if (l === 'nothing') { this.i++; return { k: 'lit', v: null, s: t.s, e: t.e }; }
        if (l === 'new') return this.parseNew();
        if (RESERVED.has(l)) this.err(`Opérande attendu avant « ${String(t.v)} »`);
        this.i++;
        return { k: 'id', name: String(t.v), l, s: t.s, e: t.e };
      }
      default:
        this.err('Opérande attendu');
    }
    return undefined as never;
  }

  private parseNew(): Node {
    const t = this.next(); // New
    let name = '';
    let last = this.peek();
    if (!last || last.t !== 'ident') this.err('Nom de type attendu après New');
    for (;;) {
      last = this.next();
      name = String(last.v);
      if (this.isOp('.') && this.peek(1)?.t === 'ident') { this.i++; continue; }
      break;
    }
    if (this.isOp('(') && this.isWord('of', 1)) {
      // type générique (Of X, Y) : ignoré
      let depth = 0;
      do {
        const x = this.next();
        if (x.t === 'op' && x.l === '(') depth++;
        else if (x.t === 'op' && x.l === ')') depth--;
      } while (depth > 0 && !this.atEnd());
    }
    let args: Node[] = [];
    if (this.isOp('(')) {
      this.i++;
      args = this.parseArgs();
      this.expectOp(')', "')' attendu");
      // tableau « New String(n) {…} » : args = taille
    }
    let init: Node[] | null = null;
    if (this.isOp('{')) {
      const a = this.parsePrimary();
      init = a.k === 'arr' ? a.items : [];
    } else if (this.isWord('from') && this.isOp('{', 1)) {
      this.i++;
      const a = this.parsePrimary();
      init = a.k === 'arr' ? a.items : [];
    }
    return { k: 'new', type: name.toLowerCase(), args, init, s: t.s, e: this.prevEnd() };
  }

  // ------------------------------------------------------------- fusion des racines RDL
  private mkBang(obj: Node, name: string, end: number): Node {
    if (obj.k === 'id' && obj.l in ROOTS) {
      return { k: 'ref', root: ROOTS[obj.l], name, nameExpr: null, prop: null, s: obj.s, e: end };
    }
    return { k: 'call', callee: obj, args: [{ k: 'lit', v: name, s: end, e: end }], s: obj.s, e: end };
  }

  private mkMem(obj: Node, name: string, end: number): Node {
    const l = name.toLowerCase();
    if (obj.k === 'id') {
      if (obj.l === 'code') return { k: 'codecall', name, args: [], paren: false, s: obj.s, e: end };
      if (obj.l === 'globals' || obj.l === 'user') return { k: 'ref', root: ROOTS[obj.l], name, nameExpr: null, prop: null, s: obj.s, e: end };
    }
    if (obj.k === 'ref' && obj.prop === null) {
      if (obj.root === 'fields' || obj.root === 'parameters' || obj.root === 'reportitems' || obj.root === 'variables' || obj.root === 'datasets') {
        return { ...obj, prop: l, e: end };
      }
      if ((obj.root === 'globals' || obj.root === 'user') && obj.name && obj.name.toLowerCase() === 'renderformat') {
        return { ...obj, name: obj.name + '.' + name, e: end };
      }
    }
    let qn: string | null = null;
    if (obj.k === 'id') qn = obj.l + '.' + l;
    else if (obj.k === 'mem' && obj.qn) qn = obj.qn + '.' + l;
    return { k: 'mem', obj, name, l, qn, s: obj.s, e: end };
  }

  private mkCall(callee: Node, args: Node[], end: number): Node {
    if (callee.k === 'id' && (callee.l === 'fields' || callee.l === 'parameters' || callee.l === 'reportitems' || callee.l === 'variables' || callee.l === 'datasets') && args.length === 1) {
      const a = args[0];
      return {
        k: 'ref', root: ROOTS[callee.l], name: a.k === 'lit' && typeof a.v === 'string' ? a.v : null,
        nameExpr: a.k === 'lit' && typeof a.v === 'string' ? null : a, prop: null, s: callee.s, e: end,
      };
    }
    if (callee.k === 'codecall' && !callee.paren) return { ...callee, args, paren: true, e: end };
    return { k: 'call', callee, args, s: callee.s, e: end };
  }
}

export interface ParsedExpr {
  ast: Node | null;
  error: ParseError | null;
  toks: Tok[];
}

/** Analyse une expression (sans le « = » initial ; `offset` = décalage dans la source d'origine). */
export function parseExpression(src: string, offset = 0): ParsedExpr {
  const raw = lex(src, offset);
  const toks = toToks(src, raw);
  const p = new Parser(src, toks);
  try {
    if (toks.length === 0) throw new ParseError('Expression vide', offset, Math.max(offset, src.length));
    for (const t of toks) if (t.t === 'error') throw new ParseError(t.err ?? 'Caractère invalide', t.s, t.e);
    const ast = p.parseExpr();
    if (!p.atEnd()) {
      const t = p.peek()!;
      if (t.t === 'op' && t.l === ')') throw new ParseError("Parenthèse fermante « ) » sans parenthèse ouvrante", t.s, t.e);
      throw new ParseError(`Syntaxe incorrecte : « ${src.slice(t.s, t.e)} » inattendu`, t.s, t.e);
    }
    return { ast, error: null, toks };
  } catch (e) {
    if (e instanceof ParseError) return { ast: null, error: e, toks };
    // dépassement de pile sur une imbrication extrême, etc.
    return { ast: null, error: new ParseError('Expression trop complexe', offset, src.length), toks };
  }
}
