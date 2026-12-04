/// <reference types="node" />
import assert from 'node:assert/strict';
import test from 'node:test';
import { FUNCTION_DOCS, complete, diagnose, evaluate, tokenize } from './index.ts';
import type { ExprMeta } from './index.ts';

const meta: ExprMeta = {
  fields: [
    { name: 'No_', type: 'String', dataset: 'DataSet_Result' },
    { name: 'Qty', type: 'Decimal', dataset: 'DataSet_Result' },
    { name: 'Amount', type: 'Decimal', dataset: 'DataSet_Result' },
    { name: 'CustName', dataset: 'Customers' },
  ],
  parameters: ['Title', 'Cities'],
  datasets: ['DataSet_Result', 'Customers'],
  scopes: ['Table1', 'Group1'],
  codeFunctions: [{ name: 'GetData', params: ['Num', 'Group'] }, { name: 'BlankZero', params: ['Value'] }, { name: 'Reset', params: [] }],
  reportItems: ['Box1', 'Total'],
};

const types = (src: string): string[] => tokenize(src).filter((t) => t.type !== 'ws').map((t) => `${t.type}:${t.text}`);
const dx = (src: string): string[] => diagnose(src, meta).map((d) => `${d.severity}:${src.slice(d.start, d.end)}:${d.message}`);

test('tokenize : couverture contiguë et classes', () => {
  const src = '=IIf(Fields!Qty.Value > 0, Code.GetData(1, 1), Parameters!Title.Value) & "x""y" \'note';
  const toks = tokenize(src);
  assert.equal(toks.map((t) => t.text).join(''), src);
  let pos = 0;
  for (const t of toks) {
    assert.equal(t.start, pos);
    assert.equal(src.slice(t.start, t.end), t.text);
    pos = t.end;
  }
  assert.equal(pos, src.length);
  const s = types(src);
  assert.ok(s.includes('function:IIf'));
  assert.ok(s.includes('keyword:Fields'));
  assert.ok(s.includes('field:Qty'));
  assert.ok(s.includes('code:GetData'));
  assert.ok(s.includes('parameter:Title'));
  assert.ok(s.includes('number:0'));
  assert.ok(s.includes('operator:>'));
  assert.ok(s.includes('operator:&'));
  assert.ok(s.includes('punct:('));
  assert.ok(s.includes('string:"x""y"'));
  assert.ok(s.some((x) => x.startsWith('comment:')));
  assert.ok(s.includes('ident:Value'));
});

test('tokenize : globaux, mots-clés, erreurs, entrées incomplètes', () => {
  assert.deepEqual(types('=Globals!PageNumber'), ['operator:=', 'keyword:Globals', 'punct:!', 'global:PageNumber']);
  assert.ok(types('=User!UserID').includes('global:UserID'));
  assert.ok(types('=Now()').includes('function:Now'));
  assert.ok(types('=A And Not B').includes('keyword:And'));
  assert.ok(types('=True').includes('keyword:True'));
  assert.ok(types('=vbCrLf').includes('keyword:vbCrLf'));
  assert.ok(types('=1 ? 2').some((x) => x.startsWith('error:')));
  // jamais d'exception, texte toujours restitué
  for (const bad of ['=', '="abc', '=Fields!', '=(((', "=1 + 'c", '=#1/2/', '=Fields!A.', '']) {
    assert.equal(tokenize(bad).map((t) => t.text).join(''), bad);
  }
  assert.equal(tokenize('texte libre')[0].type, 'ident');
});

test('diagnose : expression valide = aucun diagnostic', () => {
  assert.deepEqual(dx('=Sum(Fields!Qty.Value, "Table1")'), []);
  assert.deepEqual(dx('=IIf(Fields!No_.Value = "A", Code.BlankZero(Fields!Amount.Value), Parameters!Title.Value)'), []);
  assert.deepEqual(dx('=Lookup(Fields!No_.Value, Fields!No_.Value, Fields!CustName.Value, "Customers")'), []);
  assert.deepEqual(dx('=Globals!PageNumber & " / " & Globals!TotalPages & User!UserID'), []);
  assert.deepEqual(dx('=ReportItems!Box1.Value'), []);
  assert.deepEqual(dx('=CType(Fields!Qty.Value, Integer) + Math.Round(2.5, 0, MidpointRounding.AwayFromZero)'), []);
  assert.deepEqual(dx('=RunningValue(Fields!Qty.Value, Sum, "Group1")'), []);
  assert.deepEqual(dx('=Fields!qty.value'), []);
  assert.deepEqual(dx('texte non expression'), []);
  assert.deepEqual(dx('=Fields("Qty").Value'), []);
  assert.deepEqual(dx('=Environment.NewLine & vbCrLf & String.Format("{0}", 1)'), []);
});

test('diagnose : syntaxe, parenthèses, guillemets', () => {
  const a = diagnose('=Sum(Fields!Qty.Value', meta);
  assert.equal(a.length, 1);
  assert.equal(a[0].severity, 'error');
  assert.match(a[0].message, /non fermé/);
  assert.equal(a[0].start, 4);
  const b = diagnose('=Fields!Qty.Value)', meta);
  assert.equal(b[0].severity, 'error');
  assert.match(b[0].message, /sans/);
  assert.equal(b[0].start, 17);
  const c = diagnose('="abc', meta);
  assert.equal(c[0].severity, 'error');
  assert.match(c[0].message, /Chaîne|guillemet/);
  const d = diagnose('=1 +', meta);
  assert.equal(d[0].severity, 'error');
  const e = diagnose('=1 2', meta);
  assert.equal(e[0].severity, 'error');
  assert.equal(e[0].start, 3);
  assert.equal(diagnose('=', meta)[0].severity, 'error');
  assert.equal(diagnose('=1 $ 2', meta)[0].severity, 'error');
});

test('diagnose : champs, paramètres, datasets, fonctions inconnus', () => {
  const f = diagnose('=Fields!Nope.Value + Fields!Qty.Value', meta);
  assert.equal(f.length, 1);
  assert.equal(f[0].severity, 'error');
  assert.equal('=Fields!Nope.Value + Fields!Qty.Value'.slice(f[0].start, f[0].end), 'Nope');
  assert.match(f[0].message, /Champ inconnu/);
  const p = diagnose('=Parameters!Nope.Value', meta);
  assert.equal(p[0].severity, 'error');
  assert.match(p[0].message, /Paramètre inconnu/);
  const l = diagnose('=Lookup(Fields!No_.Value, Fields!No_.Value, Fields!CustName.Value, "Absent")', meta);
  assert.equal(l.length, 1);
  assert.equal(l[0].severity, 'error');
  assert.match(l[0].message, /Jeu de données inconnu/);
  const fn = diagnose('=Frobnicate(1)', meta);
  assert.equal(fn[0].severity, 'warning');
  assert.match(fn[0].message, /Fonction inconnue/);
  const cf = diagnose('=Code.Nope(1)', meta);
  assert.equal(cf[0].severity, 'warning');
  assert.match(cf[0].message, /Code inconnue/);
  const sc = diagnose('=Sum(Fields!Qty.Value, "Nowhere")', meta);
  assert.equal(sc[0].severity, 'warning');
  assert.match(sc[0].message, /Portée inconnue/);
  const ar = diagnose('=Left("abc")', meta);
  assert.equal(ar[0].severity, 'warning');
  assert.match(ar[0].message, /arguments/);
  const ri = diagnose('=ReportItems!Ghost.Value', meta);
  assert.equal(ri[0].severity, 'warning');
  const fe = diagnose('=Fields!Nope.IsMissing', meta);
  assert.equal(fe[0].severity, 'error');
  // sans meta.scopes : pas de contrôle des portées
  assert.deepEqual(diagnose('=Sum(Fields!Qty.Value, "Whatever")', { ...meta, scopes: undefined }), []);
});

test('complete : champs, paramètres, globaux, Code, fonctions', () => {
  let src = '=Fields!';
  let r = complete(src, src.length, meta);
  assert.equal(r.from, 8);
  assert.equal(r.to, 8);
  assert.deepEqual(r.items.map((i) => i.label).sort(), ['Amount', 'CustName', 'No_', 'Qty']);
  assert.ok(r.items.every((i) => i.kind === 'field'));
  assert.equal(r.items.find((i) => i.label === 'Qty')?.insert, 'Qty.Value');
  assert.equal(r.items.find((i) => i.label === 'Qty')?.detail, 'Decimal · DataSet_Result');

  src = '=Fields!qt';
  r = complete(src, src.length, meta);
  assert.deepEqual(r.items.map((i) => i.label), ['Qty']);
  assert.equal(src.slice(r.from, r.to), 'qt');

  // ne double pas « .Value » s'il suit déjà le curseur
  src = '=Fields!Q.Value';
  r = complete(src, 9, meta);
  assert.equal(r.items[0].insert, 'Qty');
  assert.equal(src.slice(r.from, r.to), 'Q');

  src = '=Parameters!';
  r = complete(src, src.length, meta);
  assert.deepEqual(r.items.map((i) => i.label).sort(), ['Cities', 'Title']);
  assert.ok(r.items.every((i) => i.kind === 'parameter'));

  src = '=Globals!Pa';
  r = complete(src, src.length, meta);
  assert.deepEqual(r.items.slice(0, 2).map((i) => i.label), ['PageName', 'PageNumber']);
  assert.ok(r.items.every((i) => i.kind === 'global'));

  src = '=User!';
  assert.deepEqual(complete(src, src.length, meta).items.map((i) => i.label).sort(), ['Language', 'UserID']);

  src = '=ReportItems!';
  r = complete(src, src.length, meta);
  assert.deepEqual(r.items.map((i) => i.label).sort(), ['Box1', 'Total']);
  assert.ok(r.items.every((i) => i.kind === 'reportItem'));

  src = '=Code.';
  r = complete(src, src.length, meta);
  assert.deepEqual(r.items.map((i) => i.label).sort(), ['BlankZero', 'GetData', 'Reset']);
  const gd = r.items.find((i) => i.label === 'GetData');
  assert.equal(gd?.insert, 'GetData()');
  assert.equal(gd?.cursorOffset, 8); // entre les parenthèses
  assert.equal(gd?.detail, 'GetData(Num, Group)');
  assert.equal(r.items.find((i) => i.label === 'Reset')?.cursorOffset, 7); // après les parenthèses
  assert.ok(r.items.every((i) => i.kind === 'code'));

  src = '=IIf(Fields!A.Value, Co';
  r = complete(src, src.length, meta);
  assert.ok(r.items.some((i) => i.label === 'Code.' && i.kind === 'keyword'));
  assert.ok(r.items.some((i) => i.label === 'CountRows' && i.kind === 'function'));
  assert.equal(src.slice(r.from, r.to), 'Co');

  src = '=Lef';
  r = complete(src, src.length, meta);
  assert.equal(r.items[0].label, 'Left');
  assert.equal(r.items[0].insert, 'Left()');
  assert.equal(r.items[0].cursorOffset, 5);
  assert.match(r.items[0].detail ?? '', /Left\(texte/);
  assert.match(r.items[0].doc ?? '', /Ex\./);

  src = '=Now';
  r = complete(src, src.length, meta);
  assert.equal(r.items.find((i) => i.label === 'Now')?.cursorOffset, 5);

  src = '=1 + ';
  r = complete(src, src.length, meta);
  assert.ok(r.items.length > 50);
  assert.ok(r.items.some((i) => i.label === 'Fields!'));
  assert.ok(r.items.some((i) => i.label === 'True'));
});

test('complete : membres, chaînes (datasets / portées), cas sans résultat', () => {
  let src = '=Fields!Qty.';
  let r = complete(src, src.length, meta);
  assert.deepEqual(r.items.map((i) => i.label).sort(), ['IsMissing', 'Value']);
  src = '=Parameters!Title.';
  r = complete(src, src.length, meta);
  assert.deepEqual(r.items.map((i) => i.label).sort(), ['Count', 'IsMultiValue', 'Label', 'Value']);
  src = '=Fields!Name.Value.To';
  r = complete(src, src.length, meta);
  assert.ok(r.items.some((i) => i.label === 'ToString' && i.insert === 'ToString()'));
  assert.ok(r.items.some((i) => i.label === 'ToUpper'));

  src = '=First(Fields!No_.Value, "Da")';
  r = complete(src, src.length - 2, meta);
  assert.deepEqual(r.items.map((i) => i.label), ['DataSet_Result']);
  assert.equal(r.items[0].kind, 'dataset');
  assert.equal(src.slice(r.from, r.to), 'Da');
  src = '=Sum(Fields!Qty.Value, "")';
  r = complete(src, src.length - 2, meta);
  assert.deepEqual(r.items.map((i) => i.label).sort(), ['Customers', 'DataSet_Result', 'Group1', 'Table1']);
  src = '=Lookup(a, b, c, "")';
  r = complete(src, src.length - 2, meta);
  assert.deepEqual(r.items.map((i) => i.label).sort(), ['Customers', 'DataSet_Result']);
  src = '=Fields("")';
  r = complete(src, src.length - 2, meta);
  assert.equal(r.items.length, 4);
  assert.ok(r.items.every((i) => i.kind === 'field'));

  // pas de complétion dans un commentaire, sur un texte libre, ni après un nombre
  assert.deepEqual(complete("=1 'Fi", 6, meta).items, []);
  assert.deepEqual(complete('texte', 3, meta).items, []);
  assert.deepEqual(complete('=1 ', 3, meta).items, []);
  assert.deepEqual(complete('="abc"', 4, meta).items, []);
});

test('FUNCTION_DOCS : cohérence avec les fonctions réellement évaluables', () => {
  assert.ok(FUNCTION_DOCS.length >= 100, `seulement ${FUNCTION_DOCS.length} fonctions documentées`);
  const cats = new Set(FUNCTION_DOCS.map((d) => d.category));
  for (const c of ['Text', 'Date', 'Math', 'Logic', 'Aggregate', 'Conversion', 'Inspection', 'Lookup', 'Other']) assert.ok(cats.has(c as never), c);
  const seen = new Set<string>();
  const ctx = { rows: [{ A: 1, B: 2, Amount: 3, Qty: 4 }], row: { A: 1, B: 2, Amount: 3, Qty: 4 }, culture: 'en-US', datasets: { Customers: [], Lines: [] }, parameters: { Cities: ['a', 'b'], Nos: ['1'] } };
  for (const d of FUNCTION_DOCS) {
    assert.ok(!seen.has(d.name.toLowerCase()), `doublon ${d.name}`);
    seen.add(d.name.toLowerCase());
    assert.ok(d.signature && d.doc && d.example.startsWith('='), d.name);
    const r = evaluate(d.example, ctx);
    // l'exemple doit au moins être syntaxiquement correct et appeler une fonction connue
    assert.ok(r.ok || !/pas définie|Syntaxe|attendu|inattendu|arguments/i.test(r.error ?? ''), `${d.name} : ${d.example} -> ${r.error}`);
  }
});
