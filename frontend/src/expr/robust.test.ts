/// <reference types="node" />
import assert from 'node:assert/strict';
import test from 'node:test';
import { complete, createCodeHost, diagnose, evaluate, formatValue, tokenize } from './index.ts';
import type { ExprMeta } from './index.ts';

const meta: ExprMeta = {
  fields: [{ name: 'A' }, { name: 'B' }],
  parameters: ['P'],
  datasets: ['DS'],
  scopes: ['G'],
  codeFunctions: [{ name: 'F', params: ['x'] }],
  reportItems: ['T'],
};

// PRNG déterministe (mulberry32)
function rng(seed: number): () => number {
  let a = seed;
  return () => {
    a = (a + 0x6d2b79f5) | 0;
    let t = Math.imul(a ^ (a >>> 15), 1 | a);
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

const PARTS = [
  '=', 'Fields!', 'A', '.Value', 'Parameters!', 'P', '(', ')', ',', '"', '""', "'", ' ', '+', '-', '&', 'IIf', 'Sum', 'First', 'Code.', 'F', '1', '2.5', '#',
  '#1/1/2024#', 'And', 'Not', 'Is', 'Nothing', 'Like', '\\', '^', 'Mod', '{', '}', '!', '.', 'Globals!PageNumber', 'Lookup', 'DS', '\n', '_', '[', ']',
  '&H', 'é', '“', '<>', '<=', ':=', '$', 'New', 'CType', 'Format', '"N2"',
];

test('aucune exception sur des entrées aléatoires (evaluate / tokenize / diagnose / complete)', () => {
  const r = rng(12345);
  const host = createCodeHost('Public Function F(x)\n Return x\nEnd Function');
  for (let n = 0; n < 4000; n++) {
    let s = '=';
    const len = 1 + Math.floor(r() * 14);
    for (let i = 0; i < len; i++) s += PARTS[Math.floor(r() * PARTS.length)];
    const res = evaluate(s, { row: { A: 1, B: 'x' }, rows: [{ A: 1 }], code: host, parameters: { P: 2 } });
    assert.equal(typeof res.ok, 'boolean');
    assert.equal(typeof res.text, 'string');
    const toks = tokenize(s);
    assert.equal(toks.map((t) => t.text).join(''), s);
    diagnose(s, meta);
    const cur = Math.floor(r() * (s.length + 1));
    const c = complete(s, cur, meta);
    assert.ok(c.from <= c.to || c.items.length === 0);
  }
});

test('troncatures de vraies expressions BC : jamais d\'exception, diagnostics cohérents', () => {
  const real = [
    '=Code.SetData(Cstr(Fields!CustAddr1.Value) + Chr(177) + \r\nCstr(Fields!CustAddr2.Value) + Chr(177) + \r\nCstr(Fields!CustAddr3.Value),1)',
    '=IIF(Fields!Type_Line.Value = 1, Code.BlankZero(Fields!Qty.Value), Format(Fields!Amount.Value, "N2"))',
    '=Replace(Replace(Code.GetDataDict("PageCaption"), "%1", Globals!PageNumber), "%2", Globals!TotalPages) \'PageCaption',
    '=RunningValue(Fields!LineAmt_SalesLine.Value, Sum, "InvoiceNo")',
    '=Cstr(Choose(2,Split(Cstr(ReportItems!AllData.Value),Chr(177)))) & Globals!PageNumber',
  ];
  for (const e of real) {
    for (let k = 1; k <= e.length; k++) {
      const part = e.slice(0, k);
      evaluate(part, {});
      diagnose(part, meta);
      tokenize(part);
      complete(part, k, meta);
    }
  }
  assert.ok(true);
});

test('Uint8Array, TimeSpan, CultureInfo, tableaux, valeurs exotiques', () => {
  const bytes = new Uint8Array([72, 105]);
  const r = evaluate('=System.Convert.ToBase64String(Fields!Img.Value)', { row: { Img: bytes } });
  assert.equal(r.text, 'SGk=');
  assert.equal(evaluate('=Convert.ToBase64String(Fields!Img.Value)', { row: { Img: 'dejaencode' } }).text, 'dejaencode');
  assert.equal(evaluate('=Fields!Img.Value.Length', { row: { Img: bytes } }).text, '2');
  assert.ok((evaluate('=Fields!Img.Value', { row: { Img: bytes } }).value as Uint8Array) instanceof Uint8Array);
  assert.equal(evaluate('=Convert.FromBase64String("SGk=").Length', {}).text, '2');
  assert.equal(evaluate('=(#3/15/2024# - #3/10/2024#).TotalDays', {}).text, '5');
  assert.equal(evaluate('=(1234.5).ToString("N2", CultureInfo.InvariantCulture)', { culture: 'fr-FR' }).text, '1,234.50');
  assert.equal(evaluate('=Fields!X.Value', { row: { X: undefined } }).value, null);
  assert.equal(evaluate('=Fields!X.Value & "!"', { row: { X: null } }).text, '!');
  assert.equal(evaluate('=Sum(Fields!X.Value)', { rows: [{ X: '1,5' }, { X: 2 }, { X: null }, { X: 'abc' }], culture: 'fr-FR' }).text, '3,5');
  assert.equal(evaluate('=Count(Fields!X.Value)', { rows: [{ X: 1 }, { X: null }, { X: 'a' }] }).text, '2');
  assert.equal(evaluate('=Sum(Fields!X.Value)', {}).text, '0');
  assert.equal(evaluate('=CountRows()', {}).text, '0');
  assert.equal(evaluate('=First(Fields!X.Value)', { rows: [] }).value, null);
  assert.equal(formatValue(new Uint8Array(2), 'N2'), 'System.Byte[]');
  assert.equal(evaluate('=Join(Parameters!M.Value, ",")', { parameters: { M: [1, 2, 3] } }).text, '1,2,3');
  assert.equal(evaluate('=Fields!x.Value', { row: { X: 1 } }).text, '1');
});

test('commentaires, continuation de ligne, retours chariot, identifiants accentués', () => {
  assert.equal(evaluate('=1 + 2 \'commentaire', {}).text, '3');
  assert.equal(evaluate('=1 +\r\n 2', {}).text, '3');
  assert.equal(evaluate('="a" & _\r\n "b"', {}).text, 'ab');
  assert.equal(evaluate('=Fields!Prélèvement_clt.Value', { row: { Prélèvement_clt: 'ok' } }).text, 'ok');
  assert.equal(evaluate('=Parameters!Libellé_Caption.Value', { parameters: { Libellé_Caption: 'L' } }).text, 'L');
  assert.equal(evaluate('=   Fields!A.Value   ', { row: { A: 1 } }).text, '1');
  assert.equal(evaluate('=[Fields]!A.Value', { row: { A: 1 } }).ok, true);
  assert.equal(evaluate('=cstr(1)+"x"', {}).text, '1x');
  assert.equal(evaluate('=First(Fields!A.Value) + " " + format(Countdistinct(Fields!A.Value))', { rows: [{ A: 'u' }, { A: 'u' }] }).text, 'u 1');
});

test('imbrications extrêmes : erreur propre, pas d’exception', () => {
  const deep = '=' + '('.repeat(20000) + '1' + ')'.repeat(20000);
  const r = evaluate(deep, {});
  assert.equal(typeof r.ok, 'boolean');
  assert.ok(Array.isArray(diagnose(deep, meta)));
  const chain = '=' + Array.from({ length: 3000 }, () => '1').join(' + ');
  const c = evaluate(chain, {});
  assert.ok(c.ok ? c.text === '3000' : /./.test(c.error ?? ''));
  assert.equal(evaluate('=' + '"a" & '.repeat(500) + '"b"', {}).text.length, 501);
});
