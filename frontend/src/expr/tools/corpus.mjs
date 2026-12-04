// Analyse du corpus RDL/RDLC (hors build) :
//   node src/expr/tools/corpus.mjs [dossier-corpus] [--fails=fichier.txt]
// Mesure : taux de parse, taux d'évaluation sur données synthétiques, blocs <Code> chargés/exécutés,
// faux positifs « error » de diagnose() avec le vrai meta de chaque rapport.

import fs from 'node:fs';
import path from 'node:path';
import { createCodeHost } from '../code.ts';
import { diagnose } from '../editor.ts';
import { evaluate, parseCached } from '../evaluate.ts';

const DEFAULT_DIR = process.env.RDLC_CORPUS_DIR ?? 'corpus';
const args = process.argv.slice(2);
const dir = args.find((a) => !a.startsWith('--')) ?? DEFAULT_DIR;
const failsFile = (args.find((a) => a.startsWith('--fails=')) ?? '').slice(8) || null;

const dec = (s) => s.replace(/&lt;/g, '<').replace(/&gt;/g, '>').replace(/&quot;/g, '"').replace(/&apos;/g, "'")
  .replace(/&#x([0-9a-fA-F]+);/g, (_, h) => String.fromCodePoint(parseInt(h, 16)))
  .replace(/&#(\d+);/g, (_, d) => String.fromCodePoint(+d)).replace(/&amp;/g, '&');

// ---------------------------------------------------------------- extraction
const reports = [];
for (const f of fs.readdirSync(dir)) {
  if (!/\.rdlc?$/i.test(f)) continue;
  const t = fs.readFileSync(path.join(dir, f), 'utf8');
  const r = { file: f, exprs: [], code: null, datasets: new Map(), params: new Map(), scopes: new Set(), items: new Set() };
  let m;
  const re = /<([A-Za-z_][\w.:]*)(?:\s[^>]*)?>([^<]*)<\/\1>/g;
  while ((m = re.exec(t))) {
    if (m[1] === 'Code') { r.code = dec(m[2]); continue; }
    const v = dec(m[2]);
    if (v.charCodeAt(0) === 61) r.exprs.push({ el: m[1], text: v });
  }
  for (const d of t.matchAll(/<DataSet\s+Name="([^"]*)"[^>]*>([\s\S]*?)<\/DataSet>/g)) {
    const fields = [];
    for (const fm of d[2].matchAll(/<Field\s+Name="([^"]*)"[^>]*>([\s\S]*?)<\/Field>/g)) {
      const ty = /<rd:TypeName>([^<]*)<\/rd:TypeName>/.exec(fm[2]);
      const df = /<DataField>([^<]*)<\/DataField>/.exec(fm[2]);
      fields.push({ name: dec(fm[1]), type: ty ? ty[1] : undefined, dataField: df ? dec(df[1]) : undefined });
    }
    r.datasets.set(dec(d[1]), fields);
  }
  for (const p of t.matchAll(/<ReportParameter\s+Name="([^"]*)"[^>]*>([\s\S]*?)<\/ReportParameter>/g)) {
    const dt = /<DataType>([^<]*)<\/DataType>/.exec(p[2]);
    r.params.set(dec(p[1]), dt ? dt[1] : 'String');
  }
  for (const g of t.matchAll(/<(?:Group|Tablix|Rectangle|Chart|List|Table|Matrix)\s+Name="([^"]*)"/g)) r.scopes.add(dec(g[1]));
  for (const g of t.matchAll(/<(?:Textbox|Image|Rectangle|Chart|Tablix|Subreport|Line)\s+Name="([^"]*)"/g)) r.items.add(dec(g[1]));
  reports.push(r);
}

// ---------------------------------------------------------------- utilitaires
const pct = (a, b) => (b === 0 ? '100.00' : ((100 * a) / b).toFixed(2));
const norm = (msg) => msg.replace(/« [^»]*»/g, '«…»').replace(/"[^"]*"/g, '"…"').replace(/\d+/g, 'N').slice(0, 110);
function bump(map, key, sample) {
  const e = map.get(key) ?? { n: 0, sample };
  e.n++;
  map.set(key, e);
}
function top(map, n = 8) {
  return [...map].sort((a, b) => b[1].n - a[1].n).slice(0, n).map(([k, v]) => `    ${String(v.n).padStart(4)} × ${k}${v.sample ? `   ex: ${v.sample.slice(0, 90).replace(/\s+/g, ' ')}` : ''}`);
}

// ---------------------------------------------------------------- 1. parse
const distinct = new Map(); // texte -> premier rapport
let occurrences = 0;
for (const r of reports) for (const e of r.exprs) { occurrences++; if (!distinct.has(e.text)) distinct.set(e.text, r); }
let parseOk = 0;
const parseFail = new Map();
for (const text of distinct.keys()) {
  const p = parseCached(text);
  if (p.ast) parseOk++;
  else bump(parseFail, norm(p.error?.message ?? '?'), text);
}

// ---------------------------------------------------------------- 2. évaluation synthétique
const DATE_RE = /(date|datum|dato)/i;
const TEXT_RE = /(caption|lbl|label|text|txt|name|desc|addr|format|code|no_?$|number|ref|comment|email|phone|city|country|iban|bic|swift)/i;
const NUM_RE = /(amount|amt|qty|quantity|price|cost|total|pct|vat|disc|weight|base|rate|balance|value|sum|debit|credit|line)/i;

function gen(name, type, variant, i) {
  const ty = (type ?? '').toLowerCase();
  if (ty.includes('datetime')) return new Date(2024, 2, 15 + i);
  if (ty.includes('decimal') || ty.includes('double') || ty.includes('int') || ty.includes('single')) return 12.5 + i;
  if (ty.includes('bool')) return true;
  if (variant === 3) return 'Test';
  if (DATE_RE.test(name) && !TEXT_RE.test(name.replace(DATE_RE, ''))) return new Date(2024, 2, 15 + i);
  if (variant === 2) return 12.5 + i;
  if (variant === 1) return NUM_RE.test(name) ? 12.5 + i : '12.5';
  return NUM_RE.test(name) && !/(caption|lbl|label|text|txt)/i.test(name) ? 12.5 + i : 'Abc';
}

function buildCtx(r, host, variant) {
  const mkRows = (fields) => [0, 1, 2].map((i) => Object.fromEntries(fields.map((f) => [f.name, gen(f.name, f.type, variant, i)])));
  const all = [];
  const seen = new Set();
  for (const fs_ of r.datasets.values()) for (const f of fs_) if (!seen.has(f.name)) { seen.add(f.name); all.push(f); }
  const rows = mkRows(all);
  const datasets = {};
  for (const [n, fs_] of r.datasets) datasets[n] = mkRows(fs_);
  const scopes = {};
  for (const s of r.scopes) scopes[s] = rows;
  const parameters = {};
  const labels = {};
  for (const [n, ty] of r.params) { parameters[n] = gen(n, ty, variant === 3 ? 3 : 0, 0); labels[n] = 'Label'; }
  return {
    row: rows[1], rows, rowNumber: 2, scopes, datasets, parameters, parameterLabels: labels,
    globals: { PageNumber: 2, TotalPages: 5, ReportName: 'Rapport', ExecutionTime: new Date(2024, 2, 15, 10, 30), OverallPageNumber: 2, 'RenderFormat.Name': 'PDF' },
    user: { UserID: 'DOMAIN\\user', Language: 'fr-FR' },
    reportItems: () => 2,
    variables: {},
    code: host,
    culture: 'fr-FR',
  };
}

const hosts = new Map();
const hostFor = (r) => {
  if (!hosts.has(r)) hosts.set(r, createCodeHost(r.code));
  return hosts.get(r);
};

let evalOk = 0;
const evalFail = new Map();
const evalFailList = [];
const byReport = new Map();
for (const [text, r] of distinct) {
  if (!byReport.has(r)) byReport.set(r, []);
  byReport.get(r).push(text);
}
for (const [r, texts] of byReport) {
  const host = hostFor(r);
  // « SetData » & co. d'abord (l'appelant gère l'ordre)
  texts.sort((a, b) => Number(/Code\.(Set|Load|Reset|Toggle|Init)/i.test(b)) - Number(/Code\.(Set|Load|Reset|Toggle|Init)/i.test(a)));
  for (const text of texts) {
    let ok = false;
    let lastErr = '';
    for (let v = 0; v < 4 && !ok; v++) {
      const res = evaluate(text, buildCtx(r, host, v));
      if (res.ok) ok = true;
      else lastErr = res.error ?? '?';
    }
    if (ok) evalOk++;
    else { bump(evalFail, norm(lastErr), text); evalFailList.push(`[${r.file}] ${lastErr}\n    ${text.slice(0, 200).replace(/\s+/g, ' ')}`); }
  }
}

// ---------------------------------------------------------------- 3. blocs <Code>
const codeDistinct = new Map();
for (const r of reports) if (r.code && r.code.trim() && !codeDistinct.has(r.code)) codeDistinct.set(r.code, r);
let codeLoaded = 0;
let codeRun = 0;
const codeFail = new Map();
const codeFailList = [];
const synth = (type, name) => {
  const t = (type ?? '').toLowerCase();
  if (t.includes('(')) return ['a', 'b'];
  if (t.includes('fields')) {
    const row = {};
    return { __fields: true, get: (n) => row[n] ?? 'v_' + n, has: () => true };
  }
  if (['integer', 'int32', 'long', 'short', 'int64', 'byte'].includes(t)) return 1;
  if (['double', 'decimal', 'single'].includes(t)) return 1.5;
  if (t === 'boolean') return true;
  if (t === 'string') return /key|name/i.test(name) ? 'k1' : 'x';
  return 'x';
};
for (const [code, r] of codeDistinct) {
  const h = createCodeHost(code);
  const loaded = h.unsupported.length === 0 && h.errors.length === 0;
  if (loaded) codeLoaded++;
  else {
    for (const u of h.unsupported) bump(codeFail, 'chargement ' + norm(u.reason), u.name);
    for (const e of h.errors) bump(codeFail, 'chargement ' + norm(e), '');
    codeFailList.push(`[${r.file}] ${[...h.unsupported.map((u) => u.name + ': ' + u.reason), ...h.errors].join(' | ')}`);
  }
  let allRun = loaded;
  for (const fn of h.functionInfos) {
    const a = fn.params.map((p, i) => synth(fn.paramTypes[i], p));
    try {
      h.call(fn.name, a, { culture: 'fr-FR' });
    } catch (e) {
      allRun = false;
      const msg = e instanceof Error ? e.message : String(e);
      bump(codeFail, 'exécution ' + norm(msg), fn.name);
      codeFailList.push(`[${r.file}] ${fn.name}: ${msg}`);
    }
  }
  if (allRun) codeRun++;
}

// ---------------------------------------------------------------- 4. diagnose (faux positifs)
let diagTotal = 0;
let diagErrors = 0;
let diagWarn = 0;
const diagErrCauses = new Map();
const diagWarnCauses = new Map();
const diagErrList = [];
const diagClass = { dangling: 0, dataFieldOnly: 0, nearMiss: 0, other: 0 };
const normName = (n) => n.normalize('NFC').toLowerCase().replace(/[^\p{L}\p{N}]/gu, '');
for (const [r, texts0] of (() => {
  const m = new Map();
  for (const r of reports) m.set(r, [...new Set(r.exprs.map((e) => e.text))]);
  return m;
})()) {
  const host = hostFor(r);
  const fields = [];
  const seen = new Set();
  for (const [dsn, fs_] of r.datasets) for (const f of fs_) fields.push({ name: f.name, type: f.type, dataset: dsn });
  void seen;
  const meta = {
    fields, parameters: [...r.params.keys()], datasets: [...r.datasets.keys()], scopes: [...r.scopes],
    codeFunctions: host.functions, reportItems: [...r.items],
  };
  for (const text of texts0) {
    diagTotal++;
    const ds = diagnose(text, meta);
    let hasErr = false;
    for (const d of ds) {
      if (d.severity === 'error') {
        hasErr = true;
        const mm = /(Champ|Paramètre) inconnu : « (.+) »/.exec(d.message);
        if (mm) {
          const nm = mm[2].toLowerCase();
          const near = normName(mm[2]);
          const names = mm[1] === 'Champ' ? fields.map((f) => f.name) : [...r.params.keys()];
          if (names.some((x) => normName(x) === near)) diagClass.nearMiss++;
          else if (mm[1] === 'Champ' && fields.some((f) => (f.dataField ?? '').toLowerCase() === nm)) diagClass.dataFieldOnly++;
          else diagClass.dangling++;
        } else diagClass.other++;
        bump(diagErrCauses, norm(d.message), text);
        diagErrList.push(`[${r.file}] ${d.message}\n    ${text.slice(0, 200).replace(/\s+/g, ' ')}`);
      } else {
        diagWarn++;
        bump(diagWarnCauses, norm(d.message), text);
      }
    }
    if (hasErr) diagErrors++;
  }
}

// ---------------------------------------------------------------- rapport
const out = [];
out.push(`Corpus : ${reports.length} fichiers, ${occurrences} expressions (${distinct.size} distinctes), ${codeDistinct.size} blocs <Code> distincts`);
out.push(`PARSE      : ${parseOk}/${distinct.size} = ${pct(parseOk, distinct.size)} %`);
out.push(...top(parseFail));
out.push(`EVAL       : ${evalOk}/${distinct.size} = ${pct(evalOk, distinct.size)} % (données synthétiques, 4 variantes de typage)`);
out.push(...top(evalFail));
out.push(`CODE chargé: ${codeLoaded}/${codeDistinct.size} = ${pct(codeLoaded, codeDistinct.size)} %`);
out.push(`CODE exécuté (toutes fonctions) : ${codeRun}/${codeDistinct.size} = ${pct(codeRun, codeDistinct.size)} %`);
out.push(...top(codeFail));
out.push(`DIAGNOSE   : ${diagTotal} expressions (rapport,texte) ; avec ≥1 erreur : ${diagErrors} (${pct(diagErrors, diagTotal)} %) ; avertissements : ${diagWarn}`);
out.push(...top(diagErrCauses));
out.push(`  classement des erreurs : référence absente du rapport (dangling) ${diagClass.dangling}, ne correspond qu'à un DataField (Name différent) ${diagClass.dataFieldOnly}, quasi-égal (casse/accents/ponctuation → faux positif possible) ${diagClass.nearMiss}, autres (syntaxe) ${diagClass.other}`);
out.push('  avertissements les plus fréquents :');
out.push(...top(diagWarnCauses, 5));
console.log(out.join('\n'));
if (failsFile) {
  fs.writeFileSync(failsFile, [
    '== PARSE ==', ...[...distinct.keys()].filter((t) => !parseCached(t).ast).map((t) => t.slice(0, 300) + '  -> ' + parseCached(t).error?.message),
    '== EVAL ==', ...evalFailList, '== CODE ==', ...codeFailList, '== DIAGNOSE ==', ...diagErrList,
  ].join('\n'));
  console.log('Détails : ' + failsFile);
}
