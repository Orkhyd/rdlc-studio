// Point d'entrée d'évaluation : cache de parse + évaluation protégée.

import './builtins.ts';
import { getCulture } from './culture.ts';
import { makeEnv } from './env.ts';
import { evalNode } from './interp.ts';
import { parseExpression } from './parser.ts';
import type { ParsedExpr } from './parser.ts';
import { sanitize, toStr } from './values.ts';
import type { EvalResult, ExprContext } from './types.ts';

const CACHE_MAX = 20000;
const cache = new Map<string, ParsedExpr>();

/** Vrai si la source est une expression RDL (commence par « = »). */
export function isExpression(source: string | null | undefined): boolean {
  return typeof source === 'string' && source.charCodeAt(0) === 61;
}

/** Analyse (avec cache) d'une source commençant par « = ». Les positions sont relatives à `source`. */
export function parseCached(source: string): ParsedExpr {
  let p = cache.get(source);
  if (p) return p;
  p = parseExpression(source, 1);
  if (cache.size >= CACHE_MAX) cache.clear();
  cache.set(source, p);
  return p;
}

export function clearParseCache(): void {
  cache.clear();
}

export function evaluate(source: string, ctx: ExprContext): EvalResult {
  if (!isExpression(source)) {
    const s = source ?? '';
    return { ok: true, value: s, text: s };
  }
  const p = parseCached(source);
  if (!p.ast) return { ok: false, text: '#Error', error: p.error ? p.error.message : 'Expression invalide' };
  const cul = getCulture(ctx.culture);
  try {
    const raw = evalNode(p.ast, makeEnv(ctx, cul));
    const value = sanitize(raw);
    return { ok: true, value, text: toStr(value, cul) };
  } catch (e) {
    const msg = e instanceof Error ? e.message : String(e);
    return { ok: false, text: '#Error', error: msg };
  }
}
