/// <reference types="node" />
import assert from 'node:assert/strict';
import test from 'node:test';
import { evaluate, isExpression } from './index.ts';
import type { ExprContext } from './index.ts';

const rows = [
  { No: 'A', Qty: 1, Amount: 10, Grp: 'g1', Name: 'Alpha', D: new Date(2024, 0, 31) },
  { No: 'B', Qty: 2, Amount: 20.5, Grp: 'g1', Name: 'Beta', D: new Date(2024, 1, 29) },
  { No: 'C', Qty: 3, Amount: 30, Grp: 'g2', Name: null, D: new Date(2024, 2, 15) },
];
const customers = [
  { No: 'C1', Name: 'Contoso' },
  { No: 'C2', Name: 'Fabrikam' },
  { No: 'C2', Name: 'Fabrikam bis' },
];

function ctx(extra: Partial<ExprContext> = {}): ExprContext {
  return {
    row: rows[1], rows, rowNumber: 2,
    scopes: { Group1: rows.slice(0, 2), Grp2: rows.slice(2) },
    datasets: { Customers: customers, DataSet_Result: rows },
    parameters: { Title: 'Report', Count: 5, Cities: ['Paris', 'Lyon'], When: new Date(2024, 4, 1) },
    parameterLabels: { Title: 'The report' },
    globals: { PageNumber: 3, TotalPages: 9, ReportName: 'Sales', ExecutionTime: new Date(2024, 5, 1, 14, 5, 9), 'RenderFormat.Name': 'PDF' },
    user: { UserID: 'DOM\\bob', Language: 'fr-FR' },
    reportItems: (n) => (n === 'Box' ? 42 : null),
    variables: { V1: 7 },
    culture: 'en-US',
    ...extra,
  };
}

/** Évalue et retourne `text`, en échouant si l'évaluation est en erreur. */
function t(src: string, c: ExprContext = ctx()): string {
  const r = evaluate(src, c);
  assert.equal(r.ok, true, `${src} -> ${r.error}`);
  return r.text;
}
function v(src: string, c: ExprContext = ctx()): unknown {
  const r = evaluate(src, c);
  assert.equal(r.ok, true, `${src} -> ${r.error}`);
  return r.value;
}
function fails(src: string, c: ExprContext = ctx()): string {
  const r = evaluate(src, c);
  assert.equal(r.ok, false, `${src} aurait dû échouer (valeur ${r.text})`);
  assert.equal(r.text, '#Error');
  return r.error ?? '';
}

test('littéraux et isExpression', () => {
  assert.equal(isExpression('=1'), true);
  assert.equal(isExpression('texte'), false);
  assert.equal(isExpression(null), false);
  assert.equal(isExpression(' =1'), false);
  assert.deepEqual(evaluate('Bonjour', ctx()).value, 'Bonjour');
  assert.equal(evaluate('Bonjour', ctx()).ok, true);
  assert.equal(v('="a""b"'), 'a"b');
  assert.equal(v('=True'), true);
  assert.equal(v('=nothing'), null);
  assert.equal(t('=Nothing'), '');
  assert.equal(v('=&HFF'), 255);
  assert.equal(v('=1.5D'), 1.5);
  assert.equal(v('=2.5F'), 2.5);
  assert.equal(v('=1E3'), 1000);
  assert.equal(t('=#1/15/2024#'), '1/15/2024');
  assert.equal((v('=#3/5/2024 14:30:00#') as Date).getHours(), 14);
});

test('opérateurs : & vs +, précédence, division', () => {
  assert.equal(t('=1+2*3'), '7');
  assert.equal(t('=(1+2)*3'), '9');
  assert.equal(t('="a" & 1 + 2'), 'a3');
  assert.equal(t('="a" + "b"'), 'ab');
  assert.equal(t('="2" + 3'), '5');
  assert.equal(t('=2 + "3"'), '5');
  assert.equal(t('="x" + 3'), 'x3');
  assert.equal(t('=1 & 2'), '12');
  assert.equal(t('=Nothing & "x"'), 'x');
  assert.equal(t('=Nothing + 5'), '5');
  assert.equal(t('=-2^2'), '-4');
  assert.equal(t('=2^3^2'), '64');
  assert.equal(t('=2 ^ -1'), '0.5');
  assert.equal(t('=7 \\ 2'), '3');
  assert.equal(t('=7 Mod 3'), '1');
  assert.equal(t('=-7 Mod 3'), '-1');
  assert.equal(t('=7 / 2'), '3.5');
  assert.equal(t('=10 - 2 - 3'), '5');
  assert.equal(t('=2 * 3 Mod 4'), '2');
  assert.equal(t('=1 + 2 & 3'), '33');
  assert.equal(t('=1 = 1 & "x"'), 'False');
  assert.equal(t('=1/0'), 'Infinity');
  assert.match(fails('=7 \\ 0'), /zéro/);
  assert.equal(t('=0.1 + 0.2'), '0.3');
  assert.equal(t('=1 << 3'), '8');
});

test('comparaisons : casse, types mixtes, Like, Is', () => {
  assert.equal(t('="a" = "A"'), 'False');
  assert.equal(t('="a" < "b"'), 'True');
  assert.equal(t('="B" < "a"'), 'True');
  assert.equal(t('="a" <> "A"'), 'True');
  assert.equal(t('=fields!no.value = "B"'), 'True');
  assert.equal(t('="10" = 10'), 'True');
  assert.equal(t('=10 = "10"'), 'True');
  assert.equal(t('=Nothing = ""'), 'True');
  assert.equal(t('=Nothing = 0'), 'True');
  assert.equal(t('=Nothing = Nothing'), 'True');
  assert.equal(t('=Nothing Is Nothing'), 'True');
  assert.equal(t('="x" Is Nothing'), 'False');
  assert.equal(t('="x" Is Not Nothing'), 'True');
  assert.equal(t('=Fields!Name.Value Is Nothing'), 'False');
  assert.equal(t('="abc" Like "a*"'), 'True');
  assert.equal(t('="abc" Like "a?c"'), 'True');
  assert.equal(t('="a1" Like "a#"'), 'True');
  assert.equal(t('="b" Like "[a-c]"'), 'True');
  assert.equal(t('="d" Like "[!a-c]"'), 'True');
  assert.equal(t('="ABC" Like "abc"'), 'False');
  assert.equal(t('=1 < 2 And 2 < 3'), 'True');
  assert.equal(t('=2 > 3'), 'False');
  assert.equal(t('=#1/2/2024# < #1/3/2024#'), 'True');
});

test('logique : And/Or/Not/Xor/AndAlso/OrElse', () => {
  assert.equal(t('=True And False'), 'False');
  assert.equal(t('=True Or False'), 'True');
  assert.equal(t('=Not True'), 'False');
  assert.equal(t('=Not 1 = 2'), 'True');
  assert.equal(t('=True Xor True'), 'False');
  assert.equal(t('=False AndAlso 1/0 = 1'), 'False');
  assert.equal(t('=True OrElse 1/0 = 1'), 'True');
  assert.equal(t('=True Or False And False'), 'True');
  assert.equal(t('=6 And 3'), '2');
  assert.equal(t('=6 Or 3'), '7');
  assert.equal(t('=Not 0'), '-1');
  // And/Or tolérants : une erreur à droite est ignorée quand la gauche suffit
  assert.equal(t('=False And CInt("zz") = 1'), 'False');
  assert.equal(t('=IsNothing(Nothing) Or Len(Nothing.Foo) > 0'), 'True');
});

test('conversions : CStr/CDbl/CDec/CInt/CDate/CBool/Val/Convert', () => {
  assert.equal(t('=CStr(1.5)'), '1.5');
  assert.equal(t('=CStr(1.5)', ctx({ culture: 'fr-FR' })), '1,5');
  assert.equal(t('=CStr(True)'), 'True');
  assert.equal(t('=CStr(Nothing)'), '');
  assert.equal(t('=CDbl("1,234.5")'), '1234.5');
  assert.equal(t('=CDbl("1,5")', ctx({ culture: 'fr-FR' })), '1.5'.replace('.', ','));
  assert.equal(v('=CDec("12.5")'), 12.5);
  assert.equal(v('=CInt(2.5)'), 2);
  assert.equal(v('=CInt(3.5)'), 4);
  assert.equal(v('=CInt("7")'), 7);
  assert.equal(v('=CBool("true")'), true);
  assert.equal(v('=CBool(0)'), false);
  assert.equal(t('=CDate("2024-03-15")'), '3/15/2024');
  assert.equal(t('=CDate("15/03/2024")', ctx({ culture: 'fr-FR' })), '15/03/2024');
  assert.equal(v('=Val("12.5abc")'), 12.5);
  assert.equal(v('=Val("abc")'), 0);
  assert.equal(v('=Convert.ToInt32("42")'), 42);
  assert.equal(v('=Convert.ToDouble("1.5")'), 1.5);
  assert.equal(t('=Convert.ToString(12)'), '12');
  assert.equal(v('=CType("12", Integer)'), 12);
  assert.match(fails('=CInt("abc")'), /Double/);
  assert.equal(v('=Int(-2.5)'), -3);
  assert.equal(v('=Fix(-2.5)'), -2);
});

test('constantes de saut de ligne et Chr', () => {
  assert.equal(v('="a" & vbCrLf & "b"'), 'a\r\nb');
  assert.equal(v('=vbLf'), '\n');
  assert.equal(v('=vbTab'), '\t');
  assert.equal(v('=vbNewLine'), '\r\n');
  assert.equal(v('=Chr(10)'), '\n');
  assert.equal(v('=Environment.NewLine'), '\r\n');
  assert.equal(v('=vbcrlf'), '\r\n');
  assert.equal(v('=Chr(177)'), '±');
  assert.equal(v('=Asc("A")'), 65);
});

test('IIf, If(), Switch, Choose', () => {
  assert.equal(t('=IIf(1 > 2, "a", "b")'), 'b');
  assert.equal(t('=IIF(Fields!Qty.Value = 2, "deux", "autre")'), 'deux');
  // branche non prise qui échoue : sans effet
  assert.equal(t('=IIf(True, "ok", CInt("zz"))'), 'ok');
  assert.equal(t('=IIf(False, 1/0 + CInt("zz"), "ok")'), 'ok');
  assert.equal(t('=If(True, "a", "b")'), 'a');
  assert.equal(t('=If(Nothing, "dflt")'), 'dflt');
  assert.equal(t('=If("x", "dflt")'), 'x');
  assert.equal(t('=Switch(1 = 2, "a", 2 = 2, "b", True, "c")'), 'b');
  assert.equal(t('=Switch(False, "a")'), '');
  assert.equal(t('=Choose(2, "a", "b", "c")'), 'b');
  assert.equal(t('=Choose(5, "a", "b")'), '');
  assert.equal(t('=Cstr(Choose(2, Split("x;y;z", ";")))'), 'y');
  assert.equal(t('=Microsoft.VisualBasic.Interaction.IIF(True, "m", "n")'), 'm');
});

test('texte : Left/Right/Mid/Len/Trim/Replace/InStr/Split/Join…', () => {
  assert.equal(t('=Left("abcdef", 3)'), 'abc');
  assert.equal(t('=Left("ab", 10)'), 'ab');
  assert.equal(t('=Right("abcdef", 2)'), 'ef');
  assert.equal(t('=Mid("abcdef", 2, 3)'), 'bcd');
  assert.equal(t('=Mid("abcdef", 4)'), 'def');
  assert.equal(t('=Mid("abc", 9)'), '');
  assert.equal(t('=Len("héllo")'), '5');
  assert.equal(t('=Len(Nothing)'), '0');
  assert.equal(t('="[" & Trim("  x  ") & "]"'), '[x]');
  assert.equal(t('="[" & LTrim("  x  ") & "]"'), '[x  ]');
  assert.equal(t('="[" & RTrim("  x  ") & "]"'), '[  x]');
  assert.equal(t('=Replace("a-b-c", "-", "+")'), 'a+b+c');
  assert.equal(t('=Replace("aAa", "a", "x", 1, -1, 1)'), 'xxx');
  assert.equal(t('=Replace("abc", "", "x")'), 'abc');
  assert.equal(t('=InStr("hello", "ll")'), '3');
  assert.equal(t('=InStr(4, "hello hello", "ll")'), '9');
  assert.equal(t('=InStr("hello", "z")'), '0');
  assert.equal(t('=InStrRev("a/b/c", "/")'), '4');
  assert.equal(t('=UCase("abc") & LCase("DEF")'), 'ABCdef');
  assert.equal(t('=Join(Split("a,b,c", ","), "|")'), 'a|b|c');
  assert.equal(t('=UBound(Split("a,b,c", ","))'), '2');
  assert.equal(t('=Split("a,b,c", ",")(1)'), 'b');
  assert.equal(t('=StrDup(3, "ab")'), 'aaa');
  assert.equal(t('="[" & Space(2) & "]"'), '[  ]');
  assert.equal(t('=StrReverse("abc")'), 'cba');
  assert.equal(t('=StrConv("hello world", 3)'), 'Hello World');
  assert.equal(t('=Replace(Fields!Name.Value, "a", "4")'), 'Bet4');
  assert.equal(t('=GetChar("abc", 2)'), 'b');
  assert.equal(t('=Microsoft.VisualBasic.Strings.Len("abcd")'), '4');
  assert.equal(t('=Format(5)'), '5');
  assert.equal(t('=String(3, "z")'), 'zzz');
  assert.equal(t('=StrComp("a", "b")'), '-1');
});

test('inspection : IsNumeric/IsNothing/IsDate', () => {
  assert.equal(t('=IsNumeric("12.5")'), 'True');
  assert.equal(t('=IsNumeric("abc")'), 'False');
  assert.equal(t('=IsNumeric("")'), 'False');
  assert.equal(t('=IsNumeric(5)'), 'True');
  assert.equal(t('=IsNothing(Nothing)'), 'True');
  assert.equal(t('=IsNothing("")'), 'False');
  assert.equal(t('=IsNothing(Fields!Name.Value)'), 'False');
  assert.equal(t('=IsDate("2024-03-15")'), 'True');
  assert.equal(t('=IsDate("pas une date")'), 'False');
  assert.equal(t('=IsArray(Split("a,b", ","))'), 'True');
  assert.equal(t('=TypeName("a")'), 'String');
});

test('dates : Now/Today/DateAdd/DateDiff/Year/Month/MonthName/DateSerial/DatePart', () => {
  const today = new Date();
  assert.equal(v('=Year(Today())'), today.getFullYear());
  assert.equal(v('=Month(Now())'), today.getMonth() + 1);
  assert.equal(t('=DateAdd("d", 1, #1/31/2024#)'), '2/1/2024');
  assert.equal(t('=DateAdd("m", 1, #1/31/2024#)'), '2/29/2024');
  assert.equal(t('=DateAdd("yyyy", -1, #2/29/2024#)'), '2/28/2023');
  assert.equal(t('=DateAdd("h", 5, #1/1/2024 22:00:00#)', ctx({ culture: 'fr-FR' })), '02/01/2024 03:00:00');
  assert.equal(v('=DateDiff("d", #1/1/2024#, #3/1/2024#)'), 60);
  assert.equal(v('=DateDiff("m", #1/31/2024#, #3/1/2024#)'), 2);
  assert.equal(v('=DateDiff("yyyy", #12/31/2023#, #1/1/2024#)'), 1);
  assert.equal(v('=Year(Fields!D.Value)'), 2024);
  assert.equal(v('=Month(Fields!D.Value)'), 2);
  assert.equal(v('=Day(Fields!D.Value)'), 29);
  assert.equal(t('=MonthName(3)'), 'March');
  assert.equal(t('=MonthName(3)', ctx({ culture: 'fr-FR' })), 'mars');
  assert.equal(t('=MonthName(3, True)'), 'Mar');
  assert.equal(t('=WeekdayName(1)'), 'Sunday');
  assert.equal(t('=DateSerial(2024, 2, 30)'), '3/1/2024');
  assert.equal(v('=DatePart("q", #5/10/2024#)'), 2);
  assert.equal(v('=DatePart("d", #5/10/2024#)'), 10);
  assert.equal(v('=Weekday(#3/15/2024#)'), 6);
  assert.equal(t('=Format(CDate("2024-03-15"), "dd/MM/yyyy")'), '15/03/2024');
  assert.equal(t('=FormatDateTime(#3/15/2024#, 2)', ctx({ culture: 'fr-FR' })), '15/03/2024');
  assert.equal(t('=Fields!D.Value.AddDays(1).ToString("yyyy-MM-dd")'), '2024-03-01');
  assert.equal(v('=Fields!D.Value.Year'), 2024);
  assert.equal(v('=DateTime.Today.Year'), today.getFullYear());
  assert.equal(v('=Hour(#3/15/2024 14:30:00#)'), 14);
});

test('maths : Round/Abs/Int/Fix/Math.*/Ceiling/Floor/Sign', () => {
  assert.equal(v('=Round(2.5)'), 2);
  assert.equal(v('=Round(3.5)'), 4);
  assert.equal(v('=Round(1.005, 2)'), 1);
  assert.equal(v('=Round(1234.5678, 2)'), 1234.57);
  assert.equal(v('=Math.Round(2.5, 0, MidpointRounding.AwayFromZero)'), 3);
  assert.equal(v('=Math.Round(2.567, 1)'), 2.6);
  assert.equal(v('=Abs(-3.5)'), 3.5);
  assert.equal(v('=Math.Abs(-4)'), 4);
  assert.equal(v('=Math.Max(3, 9)'), 9);
  assert.equal(v('=Math.Min(3, 9)'), 3);
  assert.equal(v('=Math.Pow(2, 10)'), 1024);
  assert.equal(v('=Math.Sqrt(81)'), 9);
  assert.equal(v('=Math.Ceiling(2.1)'), 3);
  assert.equal(v('=Math.Floor(2.9)'), 2);
  assert.equal(v('=Ceiling(2.1)'), 3);
  assert.equal(v('=Floor(-2.1)'), -3);
  assert.equal(v('=Sign(-8)'), -1);
  assert.equal(v('=Sqr(16)'), 4);
  assert.equal(v('=Math.PI'), Math.PI);
  assert.equal(v('=Math.Truncate(-2.9)'), -2);
});

test('agrégats : First/Last/Sum/Count/CountRows/CountDistinct/Avg/Min/Max', () => {
  assert.equal(v('=Sum(Fields!Qty.Value)'), 6);
  assert.equal(v('=SUM(Fields!Amount.Value)'), 60.5);
  assert.equal(v('=Sum(Fields!Qty.Value * 2)'), 12);
  assert.equal(v('=Sum(IIf(Fields!Qty.Value > 1, Fields!Amount.Value, 0))'), 50.5);
  assert.equal(v('=First(Fields!No.Value)'), 'A');
  assert.equal(v('=Last(Fields!No.Value)'), 'C');
  assert.equal(v('=Count(Fields!Name.Value)'), 2);
  assert.equal(v('=CountRows()'), 3);
  assert.equal(v('=CountDistinct(Fields!Grp.Value)'), 2);
  assert.equal(v('=Avg(Fields!Qty.Value)'), 2);
  assert.equal(v('=Min(Fields!Amount.Value)'), 10);
  assert.equal(v('=Max(Fields!Amount.Value)'), 30);
  assert.equal(v('=Max(Fields!No.Value)'), 'C');
  assert.equal(v('=Sum(Fields!Qty.Value, "Group1")'), 3);
  assert.equal(v('=First(Fields!No.Value, "Grp2")'), 'C');
  assert.equal(v('=CountRows("Group1")'), 2);
  assert.equal(v('=Sum(Fields!Qty.Value, "DataSet_Result")'), 6);
  assert.equal(v('=Sum(Fields!Qty.Value, "group1")'), 3);
  assert.equal(v('=Max(3, 8)'), 8);
  assert.equal(Number((v('=StDevP(Fields!Qty.Value)') as number).toFixed(4)), 0.8165);
  assert.equal(v('=Sum(Fields!Qty.Value, "Inconnu")'), 6);
});

test('RunningValue/RowNumber/Previous/InScope/Level', () => {
  assert.equal(v('=RunningValue(Fields!Qty.Value, Sum, Nothing)'), 3);
  assert.equal(v('=RunningValue(Fields!Qty.Value, Sum, Nothing)', ctx({ rowNumber: 3, row: rows[2] })), 6);
  assert.equal(v('=RunningValue(Fields!Qty.Value, Count, "Group1")', ctx({ rowNumber: 1, row: rows[0] })), 1);
  assert.equal(v('=RowNumber(Nothing)'), 2);
  assert.equal(v('=RowNumber("Group1")'), 2);
  assert.equal(v('=Previous(Fields!Qty.Value)'), 1);
  assert.equal(v('=Previous(Fields!Qty.Value)', ctx({ rowNumber: 1, row: rows[0] })), null);
  assert.equal(v('=InScope("Group1")'), true);
  assert.equal(v('=InScope("Nope")'), false);
  assert.equal(v('=Level()'), 0);
  assert.equal(v('=IIf(CountRows("Group1") = RowNumber("Group1"), True, False)'), true);
});

test('Lookup / LookupSet', () => {
  const c = ctx({ row: { CustNo: 'C2' } });
  assert.equal(v('=Lookup(Fields!CustNo.Value, Fields!No.Value, Fields!Name.Value, "Customers")', c), 'Fabrikam');
  assert.equal(t('=Join(LookupSet(Fields!CustNo.Value, Fields!No.Value, Fields!Name.Value, "Customers"), "; ")', c), 'Fabrikam; Fabrikam bis');
  assert.equal(v('=Lookup("zz", Fields!No.Value, Fields!Name.Value, "Customers")', c), null);
  assert.equal(v('=Lookup(Fields!CustNo.Value, Fields!No.Value, Fields!Name.Value, "Absent")', c), null);
});

test('références : Fields / Parameters / Globals / User / ReportItems / Variables', () => {
  assert.equal(t('=Fields!No.Value'), 'B');
  assert.equal(t('=Fields("No").Value'), 'B');
  assert.equal(t('=FIELDS!NO.VALUE'), 'B');
  assert.equal(t('=Fields!Missing.IsMissing'), 'True');
  assert.equal(t('=Fields!No.IsMissing'), 'False');
  assert.equal(v('=Fields!Missing.Value'), null);
  assert.equal(t('=Parameters!Title.Value'), 'Report');
  assert.equal(t('=Parameters!Title.Label'), 'The report');
  assert.equal(t('=Parameters!Count.Value + 1'), '6');
  assert.equal(t('=Join(Parameters!Cities.Value, "/")'), 'Paris/Lyon');
  assert.equal(t('=Parameters!Cities.Value(1)'), 'Lyon');
  assert.equal(t('=Parameters!Cities.Count'), '2');
  assert.equal(t('=Globals!PageNumber & " / " & Globals!TotalPages'), '3 / 9');
  assert.equal(t('=Globals!ReportName'), 'Sales');
  assert.equal(t('=Globals!RenderFormat.Name'), 'PDF');
  assert.equal(t('=Globals!PageNumber.ToString()'), '3');
  assert.equal(t('="Page " + Globals!PageNumber.ToString()'), 'Page 3');
  assert.equal(t('=User!UserID'), 'DOM\\bob');
  assert.equal(t('=User!Language'), 'fr-FR');
  assert.equal(t('=ReportItems!Box.Value + 1'), '43');
  assert.equal(t('=Variables!V1.Value'), '7');
  assert.equal(t('=Fields!Name.Value', ctx({ row: rows[2] })), '');
});

test('méthodes .NET sur valeurs', () => {
  assert.equal(t('=Fields!Name.Value.ToUpper()'), 'BETA');
  assert.equal(t('=Fields!Name.Value.Length'), '4');
  assert.equal(t('=Fields!Name.Value.Substring(1, 2)'), 'et');
  assert.equal(t('=Fields!Name.Value.Replace("e", "E")'), 'BEta');
  assert.equal(t('="  x ".Trim()'), 'x');
  assert.equal(t('=Fields!Name.Value.Contains("et")'), 'True');
  assert.equal(t('=Fields!Name.Value.StartsWith("Be")'), 'True');
  assert.equal(t('=Fields!Name.Value.EndsWith("x")'), 'False');
  assert.equal(t('=Fields!Name.Value.IndexOf("t")'), '2');
  assert.equal(t('="a;b;c".Split(";"c)(2)'), 'c');
  assert.equal(t('=Fields!Amount.Value.ToString("N2")'), '20.50');
  assert.equal(t('=Fields!Amount.Value.ToString("0.0")'), '20.5');
  assert.equal(t('=(1234.5).ToString("#,##0.00")'), '1,234.50');
  assert.equal(t('=Fields!Name.Value.PadLeft(6, "*")'), '**Beta');
  assert.equal(t('=Parameters!Cities.Value.Length'), '2');
  assert.equal(t('=String.Format("{0}-{1:N1}", "a", 2.25)'), 'a-2.3');
  assert.equal(t('=String.Join(",", "a", "b")'), 'a,b');
  assert.equal(t('=String.IsNullOrEmpty("")'), 'True');
  assert.equal(t('=Nothing.ToString()'), '');
});

test('erreurs claires, jamais d\'exception', () => {
  assert.match(fails('=Foo(1)'), /Foo/);
  assert.match(fails('=1 +'), /./);
  assert.match(fails('=(1'), /./);
  assert.match(fails('="abc'), /Chaîne/);
  assert.match(fails('=Left("a")'), /arguments/);
  assert.match(fails('=Code.X()'), /<Code>/);
  assert.match(fails('=bar'), /bar/);
  assert.equal(evaluate('=', ctx()).ok, false);
  assert.match(fails('=1 2'), /inattendu/);
  assert.match(fails('=Fields!A.Foo'), /Foo|foo/i);
});

test('cache et performance', () => {
  const c = ctx();
  const exprs = ['=Fields!Qty.Value * 2 + 1', '=IIf(Fields!No.Value = "B", "x", "y") & Left(Fields!Name.Value, 2)', '=Format(Fields!Amount.Value, "N2")', '=Sum(Fields!Qty.Value)'];
  for (const e of exprs) evaluate(e, c);
  const N = 20000;
  const t0 = performance.now();
  for (let i = 0; i < N; i++) evaluate(exprs[i & 3], c);
  const us = ((performance.now() - t0) * 1000) / N;
  console.log(`  perf : ${us.toFixed(2)} µs / évaluation (moyenne sur 4 expressions typiques)`);
  assert.ok(us < 20, `évaluation trop lente : ${us.toFixed(1)} µs`);
});
