// Outils d'éditeur : coloration (tokenize), diagnostics (diagnose) et complétion (complete).

import './builtins.ts';
import { CONSTS, REGISTRY } from './env.ts';
import { FUNCTION_DOCS } from './docs.ts';
import { isExpression, parseCached } from './evaluate.ts';
import { lex } from './lexer.ts';
import type { RawTok } from './lexer.ts';
import { normQn } from './interp.ts';
import type { Node } from './parser.ts';
import { toToks } from './parser.ts';
import type { Completion, Diagnostic, ExprMeta, Token, TokenType } from './types.ts';

const KEYWORDS = new Set([
  'and', 'or', 'not', 'xor', 'andalso', 'orelse', 'mod', 'is', 'isnot', 'like', 'true', 'false', 'nothing', 'new', 'then', 'else', 'elseif',
  'to', 'in', 'as', 'of',
]);
const ROOTS = new Set(['fields', 'parameters', 'globals', 'user', 'reportitems', 'variables', 'datasets', 'code']);

const GLOBALS = [
  'PageNumber', 'TotalPages', 'ExecutionTime', 'ReportName', 'ReportFolder', 'ReportServerUrl', 'Language', 'OverallPageNumber',
  'OverallTotalPages', 'PageName', 'RenderFormat.Name', 'RenderFormat.IsInteractive',
];
const USER = ['UserID', 'Language'];
const GLOBAL_SET = new Set(GLOBALS.map((g) => g.toLowerCase()).concat(['renderformat', 'builtinfields']));
const USER_SET = new Set(USER.map((g) => g.toLowerCase()));

// ------------------------------------------------------------------ tokenize

function isPunct(v: string): boolean {
  return v === '(' || v === ')' || v === ',' || v === '.' || v === '!' || v === '{' || v === '}' || v === ':';
}

/** Découpe la source en jetons contigus classés pour la coloration (tolérant aux expressions incomplètes). */
export function tokenize(source: string): Token[] {
  const out: Token[] = [];
  let off = 0;
  if (source.charCodeAt(0) === 61) {
    out.push({ type: 'operator', start: 0, end: 1, text: '=' });
    off = 1;
  }
  const raw = lex(source, off);
  // indices des jetons significatifs
  const sig: number[] = [];
  raw.forEach((r, i) => { if (r.t !== 'ws' && r.t !== 'nl' && r.t !== 'comment') sig.push(i); });
  const pos = new Map<number, number>();
  sig.forEach((ri, k) => pos.set(ri, k));
  const tk = (k: number): RawTok | undefined => (k >= 0 && k < sig.length ? raw[sig[k]] : undefined);
  const isOpTok = (r: RawTok | undefined, v: string): boolean => !!r && r.t === 'op' && r.v === v;
  const lname = (r: RawTok | undefined): string => (r && r.t === 'ident' ? String(r.v).toLowerCase() : '');

  raw.forEach((r, i) => {
    let type: TokenType;
    switch (r.t) {
      case 'ws': case 'nl': type = 'ws'; break;
      case 'comment': type = 'comment'; break;
      case 'string': case 'char': type = 'string'; break;
      case 'number': case 'date': type = 'number'; break;
      case 'error': type = 'error'; break;
      case 'op': type = isPunct(String(r.v)) ? 'punct' : 'operator'; break;
      default: {
        const l = String(r.v).toLowerCase();
        const k = pos.get(i) ?? -1;
        const prev = tk(k - 1);
        const next = tk(k + 1);
        const root = isOpTok(prev, '!') || isOpTok(prev, '.') ? lname(tk(k - 2)) : '';
        if (isOpTok(prev, '!') && root) {
          type = root === 'fields' ? 'field' : root === 'parameters' ? 'parameter' : root === 'globals' || root === 'user' ? 'global' : 'ident';
        } else if (isOpTok(prev, '.') && root === 'code') type = 'code';
        else if (isOpTok(prev, '.') && (root === 'globals' || root === 'user') && !isOpTok(tk(k - 3), '.')) type = 'global';
        else if (isOpTok(prev, '.') || isOpTok(prev, '!')) type = isOpTok(next, '(') ? 'function' : 'ident';
        else if (l === 'if' && isOpTok(next, '(')) type = 'function';
        else if (KEYWORDS.has(l) || ROOTS.has(l)) type = 'keyword';
        else if (isOpTok(next, '(')) type = 'function';
        else if (REGISTRY.has(l) && (REGISTRY.get(l) as { min: number }).min === 0) type = 'function';
        else if (CONSTS.has(l)) type = 'keyword';
        else type = 'ident';
      }
    }
    out.push({ type, start: r.s, end: r.e, text: source.slice(r.s, r.e) });
  });
  return out;
}

// ------------------------------------------------------------------ diagnose

interface MetaIndex {
  fields: Set<string>;
  params: Set<string>;
  datasets: Set<string>;
  scopes: Set<string> | null;
  code: Set<string>;
  items: Set<string>;
}

const metaCache = new WeakMap<ExprMeta, MetaIndex>();

function indexMeta(m: ExprMeta): MetaIndex {
  let x = metaCache.get(m);
  if (x) return x;
  const lc = (a: string[]): Set<string> => new Set(a.map((s) => s.toLowerCase()));
  x = {
    fields: lc(m.fields.map((f) => f.name)),
    params: lc(m.parameters),
    datasets: lc(m.datasets),
    scopes: m.scopes ? lc(m.scopes) : null,
    code: lc(m.codeFunctions.map((f) => f.name)),
    items: lc(m.reportItems),
  };
  metaCache.set(m, x);
  return x;
}

const SCOPED_AGG = new Set(['first', 'last', 'sum', 'count', 'countdistinct', 'avg', 'min', 'max', 'stdev', 'stdevp', 'var', 'varp', 'aggregate', 'countrows', 'runningvalue', 'rownumber', 'previous', 'inscope', 'level']);
const LOOKUPS = new Set(['lookup', 'lookupset', 'multilookup']);

function nameRange(source: string, n: Node, name: string): [number, number] {
  const i = source.indexOf(name, n.s);
  return i >= 0 && i < n.e ? [i, i + name.length] : [n.s, n.e];
}

function children(n: Node): Node[] {
  switch (n.k) {
    case 'bin': return [n.l, n.r];
    case 'un': return [n.x];
    case 'call': return [n.callee, ...n.args];
    case 'mem': return [n.obj];
    case 'arr': return n.items;
    case 'new': return [...n.args, ...(n.init ?? [])];
    case 'ref': return n.nameExpr ? [n.nameExpr] : [];
    case 'codecall': return n.args;
    default: return [];
  }
}

function walk(source: string, n: Node, ix: MetaIndex, meta: ExprMeta, out: Diagnostic[], underMem: boolean): void {
  switch (n.k) {
    case 'ref': {
      const name = n.name;
      if (name !== null) {
        const ln = name.toLowerCase();
        const [s, e] = nameRange(source, n, name);
        if (n.root === 'fields' && !ix.fields.has(ln)) out.push({ start: s, end: e, message: `Champ inconnu : « ${name} »`, severity: 'error' });
        else if (n.root === 'parameters' && !ix.params.has(ln)) out.push({ start: s, end: e, message: `Paramètre inconnu : « ${name} »`, severity: 'error' });
        else if (n.root === 'reportitems' && !ix.items.has(ln)) out.push({ start: s, end: e, message: `Contrôle inconnu : « ${name} »`, severity: 'warning' });
        else if (n.root === 'globals' && !GLOBAL_SET.has(ln.split('.')[0]) && !GLOBAL_SET.has(ln)) out.push({ start: s, end: e, message: `Variable globale inconnue : « ${name} »`, severity: 'warning' });
        else if (n.root === 'user' && !USER_SET.has(ln)) out.push({ start: s, end: e, message: `Variable utilisateur inconnue : « ${name} »`, severity: 'warning' });
      }
      break;
    }
    case 'codecall': {
      if (!ix.code.has(n.name.toLowerCase())) {
        const [s, e] = nameRange(source, n, n.name);
        out.push({ start: s, end: e, message: `Fonction Code inconnue : « ${n.name} »`, severity: 'warning' });
      }
      break;
    }
    case 'id': {
      const l = n.l;
      if (!underMem && !REGISTRY.has(l) && !CONSTS.has(l) && l !== 'fields' && !ix.code.has(l)) {
        out.push({ start: n.s, end: n.e, message: `Nom inconnu : « ${n.name} »`, severity: 'warning' });
      }
      return;
    }
    case 'mem': {
      if (n.qn) {
        const q = normQn(n.qn);
        if (CONSTS.has(q) || REGISTRY.has(q)) return;
      }
      walk(source, n.obj, ix, meta, out, true);
      return;
    }
    case 'call': {
      const c = n.callee;
      let fname = '';
      if (c.k === 'id') fname = c.l;
      else if (c.k === 'mem' && c.qn) {
        const q = normQn(c.qn);
        if (REGISTRY.has(q)) fname = q;
      }
      if (fname) {
        const def = REGISTRY.get(fname);
        if (!def) {
          if (c.k === 'id') out.push({ start: c.s, end: c.e, message: `Fonction inconnue : « ${c.name} »`, severity: 'warning' });
        } else {
          if (n.args.length < def.min || n.args.length > def.max) {
            const exp = def.min === def.max ? String(def.min) : `${def.min} à ${def.max === 255 ? 'n' : def.max}`;
            out.push({ start: c.s, end: c.e, message: `${def.name} : nombre d'arguments incorrect (${n.args.length} fourni(s), ${exp} attendu(s))`, severity: 'warning' });
          }
          // portées / jeux de données littéraux
          const scopeIdx = fname === 'countrows' || fname === 'rownumber' || fname === 'inscope' || fname === 'level' ? 0 : fname === 'runningvalue' ? 2 : 1;
          if (SCOPED_AGG.has(fname) && n.args.length > scopeIdx) {
            const a = n.args[scopeIdx];
            if (a.k === 'lit' && typeof a.v === 'string' && ix.scopes && !ix.scopes.has(a.v.toLowerCase()) && !ix.datasets.has(a.v.toLowerCase())) {
              out.push({ start: a.s, end: a.e, message: `Portée inconnue : « ${a.v} »`, severity: 'warning' });
            }
          }
          if (LOOKUPS.has(fname) && n.args.length === 4) {
            const a = n.args[3];
            if (a.k === 'lit' && typeof a.v === 'string' && !ix.datasets.has(a.v.toLowerCase())) {
              out.push({ start: a.s, end: a.e, message: `Jeu de données inconnu : « ${a.v} »`, severity: 'error' });
            }
          }
          if (fname === 'ctype' || fname === 'directcast' || fname === 'trycast') {
            walk(source, n.args[0], ix, meta, out, false);
            return;
          }
          if (fname === 'runningvalue') {
            walk(source, n.args[0], ix, meta, out, false);
            for (const a of n.args.slice(2)) walk(source, a, ix, meta, out, false);
            return;
          }
        }
        if (c.k === 'id') {
          for (const a of n.args) walk(source, a, ix, meta, out, false);
          return;
        }
        if (c.k === 'mem') {
          for (const a of n.args) walk(source, a, ix, meta, out, false);
          return;
        }
      }
      break;
    }
    default:
  }
  for (const ch of children(n)) walk(source, ch, ix, meta, out, false);
}

/** Diagnostics d'une expression : syntaxe, parenthèses/guillemets, champs/paramètres/datasets inconnus. */
export function diagnose(source: string, meta: ExprMeta): Diagnostic[] {
  if (!isExpression(source)) return [];
  const out: Diagnostic[] = [];
  const raw = lex(source, 1);
  const toks = toToks(source, raw);
  let structural = false;
  // chaînes, caractères invalides
  for (const t of toks) {
    if (t.t === 'string' && t.err) { out.push({ start: t.s, end: t.e, message: t.err, severity: 'error' }); structural = true; }
    else if (t.t === 'error') { out.push({ start: t.s, end: t.e, message: t.err ?? 'Caractère invalide', severity: 'error' }); structural = true; }
  }
  // parenthèses / accolades
  const stack: { c: string; s: number; e: number }[] = [];
  for (const t of toks) {
    if (t.t !== 'op') continue;
    const v = String(t.v);
    if (v === '(' || v === '{') stack.push({ c: v, s: t.s, e: t.e });
    else if (v === ')' || v === '}') {
      const open = v === ')' ? '(' : '{';
      const top = stack[stack.length - 1];
      if (top && top.c === open) stack.pop();
      else {
        out.push({ start: t.s, end: t.e, message: `« ${v} » sans « ${open} » correspondant`, severity: 'error' });
        structural = true;
      }
    }
  }
  for (const o of stack) {
    out.push({ start: o.s, end: o.e, message: `« ${o.c} » non fermé`, severity: 'error' });
    structural = true;
  }
  const p = parseCached(source);
  if (p.error && !structural) out.push({ start: p.error.start, end: Math.max(p.error.end, p.error.start), message: p.error.message, severity: 'error' });
  if (p.ast) walk(source, p.ast, indexMeta(meta), meta, out, false);
  return out;
}

// ------------------------------------------------------------------ complete

const KEYWORD_ITEMS: [string, string][] = [
  ['And', 'Et logique'], ['Or', 'Ou logique'], ['Not', 'Négation'], ['AndAlso', 'Et logique (court-circuit)'], ['OrElse', 'Ou logique (court-circuit)'],
  ['Xor', 'Ou exclusif'], ['Mod', 'Reste de la division'], ['Is', 'Comparaison de références'], ['Like', 'Comparaison de motif'],
  ['True', 'Vrai'], ['False', 'Faux'], ['Nothing', 'Aucune valeur (null)'],
  ['vbCrLf', 'Saut de ligne (CR+LF)'], ['vbLf', 'Saut de ligne (LF)'], ['vbTab', 'Tabulation'], ['vbNewLine', 'Saut de ligne'],
  ['Environment.NewLine', 'Saut de ligne'],
];

const ROOT_ITEMS: [string, string][] = [
  ['Fields!', 'Champ du jeu de données'], ['Parameters!', 'Paramètre du rapport'], ['Globals!', 'Variable globale (PageNumber…)'],
  ['User!', 'Utilisateur (UserID, Language)'], ['ReportItems!', 'Valeur d\'un contrôle du rapport'], ['Variables!', 'Variable de rapport'],
  ['Code.', 'Fonction du bloc <Code>'],
];

const MEMBERS = [
  'ToString', 'ToUpper', 'ToLower', 'Trim', 'TrimStart', 'TrimEnd', 'Substring', 'Replace', 'Contains', 'StartsWith', 'EndsWith', 'IndexOf',
  'Split', 'PadLeft', 'PadRight', 'Length', 'Insert', 'Remove', 'ToShortDateString', 'ToLongDateString', 'AddDays', 'AddMonths', 'AddYears',
  'Year', 'Month', 'Day', 'Count',
];

function rank(label: string, prefix: string): number {
  if (!prefix) return 2;
  const l = label.toLowerCase();
  const p = prefix.toLowerCase();
  if (l === p) return 0;
  if (l.startsWith(p)) return 1;
  if (l.includes(p)) return 3;
  return -1;
}

function filterItems(items: Completion[], prefix: string): Completion[] {
  const scored: { c: Completion; r: number }[] = [];
  for (const c of items) {
    const r = rank(c.label, prefix);
    if (r >= 0) scored.push({ c, r });
  }
  scored.sort((a, b) => a.r - b.r || a.c.label.localeCompare(b.c.label));
  return scored.slice(0, 300).map((x) => x.c);
}

function isIdChar(ch: string | undefined): boolean {
  return !!ch && /[\p{L}\p{N}_]/u.test(ch);
}

/** Position de l'argument et nom de la fonction englobant le jeton `k` (parcours arrière). */
function enclosingCall(toks: RawTok[], upto: number): { name: string; argIndex: number } | null {
  let depth = 0;
  let argIndex = 0;
  for (let i = upto - 1; i >= 0; i--) {
    const t = toks[i];
    if (t.t !== 'op') continue;
    const v = String(t.v);
    if (v === ')' || v === '}') depth++;
    else if (v === '(' || v === '{') {
      if (depth === 0) {
        const nt = toks[i - 1];
        if (nt && nt.t === 'ident') return { name: String(nt.v).toLowerCase(), argIndex };
        return null;
      }
      depth--;
    } else if (v === ',' && depth === 0) argIndex++;
  }
  return null;
}

const empty = (cursor: number): { from: number; to: number; items: Completion[] } => ({ from: cursor, to: cursor, items: [] });

function fieldItems(meta: ExprMeta, after: string): Completion[] {
  const suffix = after.startsWith('.') ? '' : '.Value';
  const seen = new Set<string>();
  const out: Completion[] = [];
  for (const f of meta.fields) {
    const key = f.name.toLowerCase();
    if (seen.has(key)) continue;
    seen.add(key);
    out.push({ label: f.name, insert: f.name + suffix, kind: 'field', detail: [f.type, f.dataset].filter(Boolean).join(' · ') || 'Champ' });
  }
  return out;
}

/** Complétion à la position `cursor` (indice dans `source`). */
export function complete(source: string, cursor: number, meta: ExprMeta): { from: number; to: number; items: Completion[] } {
  if (!isExpression(source) || cursor < 1) return empty(cursor);
  const raw = lex(source, 1);
  // jeton contenant le curseur
  let inTok = -1;
  for (let i = 0; i < raw.length; i++) {
    const r = raw[i];
    if (r.s < cursor && cursor <= r.e) { inTok = i; break; }
  }
  if (inTok >= 0) {
    const r = raw[inTok];
    if (r.t === 'comment') return empty(cursor);
    if (r.t === 'string' && (cursor < r.e || r.err || source[r.e - 1] !== '"')) {
      // à l'intérieur d'une chaîne : noms de champs/paramètres/jeux de données
      const closed = !r.err && r.e - r.s >= 2;
      const contentEnd = closed ? r.e - 1 : r.e;
      if (cursor > contentEnd) return empty(cursor);
      const call = enclosingCall(raw, inTok);
      const prefix = source.slice(r.s + 1, cursor);
      const from = r.s + 1;
      const to = contentEnd;
      if (!call) return { from, to, items: [] };
      let items: Completion[] = [];
      if (call.name === 'fields' && call.argIndex === 0) {
        items = meta.fields.map((f) => ({ label: f.name, insert: f.name, kind: 'field' as const, detail: f.dataset ?? f.type ?? 'Champ' }));
      } else if (call.name === 'parameters' && call.argIndex === 0) {
        items = meta.parameters.map((p) => ({ label: p, insert: p, kind: 'parameter' as const, detail: 'Paramètre' }));
      } else if (call.name === 'reportitems' && call.argIndex === 0) {
        items = meta.reportItems.map((p) => ({ label: p, insert: p, kind: 'reportItem' as const, detail: 'Contrôle' }));
      } else if ((SCOPED_AGG.has(call.name) && call.argIndex >= 1) || (LOOKUPS.has(call.name) && call.argIndex === 3) || call.name === 'countrows' || call.name === 'rownumber' || call.name === 'inscope') {
        items = [
          ...meta.datasets.map((d) => ({ label: d, insert: d, kind: 'dataset' as const, detail: 'Jeu de données' })),
          ...(LOOKUPS.has(call.name) ? [] : (meta.scopes ?? []).map((d) => ({ label: d, insert: d, kind: 'dataset' as const, detail: 'Portée' }))),
        ];
      }
      return { from, to, items: filterItems(items, prefix) };
    }
  }
  // mot sous le curseur
  let from = cursor;
  while (from > 1 && isIdChar(source[from - 1])) from--;
  let to = cursor;
  while (to < source.length && isIdChar(source[to])) to++;
  const prefix = source.slice(from, cursor);
  // jeton significatif précédent le mot
  const sigBefore: RawTok[] = [];
  for (const r of raw) {
    if (r.e > from) break;
    if (r.t !== 'ws' && r.t !== 'nl' && r.t !== 'comment') sigBefore.push(r);
  }
  const prev = sigBefore[sigBefore.length - 1];
  const prev2 = sigBefore[sigBefore.length - 2];
  const prev3 = sigBefore[sigBefore.length - 3];
  const after = source.slice(to);
  const l2 = prev2 && prev2.t === 'ident' ? String(prev2.v).toLowerCase() : '';
  const items: Completion[] = [];

  if (prev && prev.t === 'op' && prev.v === '!') {
    if (l2 === 'fields') items.push(...fieldItems(meta, after));
    else if (l2 === 'parameters') {
      const suffix = after.startsWith('.') ? '' : '.Value';
      for (const p of meta.parameters) items.push({ label: p, insert: p + suffix, kind: 'parameter', detail: 'Paramètre' });
    } else if (l2 === 'globals') {
      for (const g of GLOBALS) items.push({ label: g, insert: g, kind: 'global', detail: 'Variable globale' });
    } else if (l2 === 'user') {
      for (const g of USER) items.push({ label: g, insert: g, kind: 'global', detail: 'Utilisateur' });
    } else if (l2 === 'reportitems') {
      const suffix = after.startsWith('.') ? '' : '.Value';
      for (const p of meta.reportItems) items.push({ label: p, insert: p + suffix, kind: 'reportItem', detail: 'Contrôle' });
    }
    return { from, to, items: filterItems(items, prefix) };
  }
  if (prev && prev.t === 'op' && prev.v === '.') {
    const rootIsCode = l2 === 'code' && !(prev3 && prev3.t === 'op' && (prev3.v === '.' || prev3.v === '!'));
    if (rootIsCode) {
      for (const f of meta.codeFunctions) {
        const hasParams = f.params.length > 0;
        items.push({
          label: f.name, insert: f.name + '()', kind: 'code', detail: `${f.name}(${f.params.join(', ')})`,
          doc: 'Fonction du bloc <Code> du rapport', cursorOffset: f.name.length + (hasParams ? 1 : 2),
        });
      }
    } else if (l2 === 'globals' || l2 === 'user') {
      for (const g of l2 === 'globals' ? GLOBALS : USER) items.push({ label: g, insert: g, kind: 'global', detail: 'Variable globale' });
    } else {
      // membre d'un champ / paramètre / valeur
      const rootTok = prev3 && prev3.t === 'op' && prev3.v === '!' ? sigBefore[sigBefore.length - 4] : undefined;
      const rl = rootTok && rootTok.t === 'ident' ? String(rootTok.v).toLowerCase() : '';
      if (rl === 'fields') for (const m of ['Value', 'IsMissing']) items.push({ label: m, insert: m, kind: 'keyword', detail: 'Propriété du champ' });
      else if (rl === 'parameters') for (const m of ['Value', 'Label', 'Count', 'IsMultiValue']) items.push({ label: m, insert: m, kind: 'keyword', detail: 'Propriété du paramètre' });
      else if (rl === 'reportitems' || rl === 'variables') items.push({ label: 'Value', insert: 'Value', kind: 'keyword', detail: 'Valeur' });
      else for (const m of MEMBERS) items.push({ label: m, insert: m === 'Length' || m === 'Year' || m === 'Month' || m === 'Day' || m === 'Count' ? m : m + '()', kind: 'function', detail: 'Membre .NET', cursorOffset: m.length + 1 });
    }
    return { from, to, items: filterItems(items, prefix) };
  }
  // position d'expression : fonctions, mots-clés, racines
  if (prefix === '' && prev && (prev.t === 'ident' && !KEYWORDS.has(String(prev.v).toLowerCase()))) return { from, to, items: [] };
  if (prefix === '' && prev && (prev.t === 'number' || prev.t === 'string') ) return { from, to, items: [] };
  for (const [r, doc] of ROOT_ITEMS) items.push({ label: r, insert: r, kind: 'keyword', detail: 'Collection', doc });
  for (const d of FUNCTION_DOCS) {
    const def = REGISTRY.get(d.name.toLowerCase());
    const zero = def !== undefined && def.min === 0 && def.max === 0;
    items.push({
      label: d.name, insert: d.name + '()', kind: 'function', detail: d.signature, doc: `${d.doc}\nEx. ${d.example}`,
      cursorOffset: d.name.length + (zero ? 2 : 1),
    });
  }
  for (const [k, doc] of KEYWORD_ITEMS) items.push({ label: k, insert: k, kind: 'keyword', detail: 'Mot-clé', doc });
  return { from, to, items: filterItems(items, prefix) };
}
