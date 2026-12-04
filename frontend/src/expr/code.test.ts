/// <reference types="node" />
import assert from 'node:assert/strict';
import test from 'node:test';
import { createCodeHost, evaluate } from './index.ts';
import type { ExprContext } from './index.ts';

// Bloc <Code> typique des rapports Business Central / NAV
const BC_CODE = `
Public Function BlankZero(ByVal Value As Decimal)
    if Value = 0 then
        Return ""
    end if
    Return Value
End Function

Public Function BlankPos(ByVal Value As Decimal)
    if Value > 0 then
        Return ""
    end if
    Return Value
End Function

Shared offset as Integer
Shared newPage as Object
Shared currentgroup1 as Object
Shared currentgroup2 as Object
Public Function GetGroupPageNumber(NewPage as Boolean, pagenumber as Integer) as Object
  If NewPage
    offset = pagenumber - 1
  End If
  Return pagenumber - offset
End Function

Public Function IsNewPage(group1 as Object, group2 as Object) As Boolean
newPage = false
If Not (group1 = currentgroup1)
    newPage = true
    currentgroup1 = group1
    currentgroup2 = group2
     ELSE
      If Not (group2 = currentgroup2)
        newPage = true
        currentgroup2 = group2
      End If
  End If
Return newPage
End Function

Shared Data1 as Object
Public Function GetData(Num as Integer, Group as integer) as Object
if Group = 1 then
   Return Cstr(Choose(Num, Split(Cstr(Data1),Chr(177))))
End If
End Function

Public Function SetData(NewData as Object,Group as integer)
  If Group = 1 and NewData <> "" Then
      Data1 = NewData
  End If
End Function

Shared NoOfCopies as integer
Public Function SetNoOfCopies(Value as integer)
        NoOfCopies = Value
End Function
Public Function GetNoOfCopies() As integer
        Return NoOfCopies
End Function
Public Function GetCopyNo() As String
  If NoOfCopies > 0 Then
    Return CStr(NoOfCopies + 1)
  Else
    Return ""
  End If
End Function

Shared Lang as String
Public Function SetLang(l as String)
  Lang = l
  Return True
End Function
Public Function GetLang() as String
  Return Lang
End Function
`;

function withHost(code: string): { host: ReturnType<typeof createCodeHost>; run: (s: string, extra?: Partial<ExprContext>) => string } {
  const host = createCodeHost(code);
  return {
    host,
    run: (s, extra = {}) => {
      const r = evaluate(s, { code: host, culture: 'en-US', ...extra });
      assert.equal(r.ok, true, `${s} -> ${r.error}`);
      return r.text;
    },
  };
}

test('catalogue des fonctions publiques', () => {
  const host = createCodeHost(BC_CODE);
  const names = host.functions.map((f) => f.name);
  assert.ok(names.includes('BlankZero'));
  assert.ok(names.includes('SetData'));
  assert.deepEqual(host.functions.find((f) => f.name === 'GetData')?.params, ['Num', 'Group']);
  assert.equal(host.unsupported.length, 0);
  assert.equal(host.errors.length, 0);
});

test('BlankZero / BlankPos', () => {
  const { run } = withHost(BC_CODE);
  assert.equal(run('=Code.BlankZero(0)'), '');
  assert.equal(run('=Code.BlankZero(5.5)'), '5.5');
  assert.equal(run('=Code.BlankZero(Nothing)'), '');
  assert.equal(run('=Code.BlankPos(5)'), '');
  assert.equal(run('=Code.BlankPos(-5)'), '-5');
  assert.equal(run('=code.blankzero(Sum(Fields!A.Value))', { rows: [{ A: 0 }, { A: 0 }] }), '');
  assert.equal(run('=Code.BlankZero(Sum(Fields!A.Value))', { rows: [{ A: 2 }, { A: 3 }] }), '5');
});

test('SetData / GetData (Split sur Chr(177))', () => {
  const { run, host } = withHost(BC_CODE);
  assert.equal(run('=Code.SetData("alpha" & Chr(177) & "beta" & Chr(177) & "gamma", 1)'), '');
  assert.equal(run('=Code.GetData(1, 1)'), 'alpha');
  assert.equal(run('=Code.GetData(3, 1)'), 'gamma');
  assert.equal(run('="N° " + code.getData(2,1)'), 'N° beta');
  assert.equal(run('=Code.GetData(9, 1)'), '');
  // SetData ne remplace pas par une chaîne vide
  run('=Code.SetData("", 1)');
  assert.equal(run('=Code.GetData(1, 1)'), 'alpha');
  // reset() réinitialise l'état partagé
  host.reset();
  assert.equal(run('=Code.GetData(1, 1)'), '');
  // groupe inexistant : la fonction ne retourne rien
  assert.equal(run('=Code.GetData(1, 2)'), '');
});

test('GetCopyNo / SetLang / GetGroupPageNumber / IsNewPage', () => {
  const { run } = withHost(BC_CODE);
  assert.equal(run('=Code.GetCopyNo()'), '');
  run('=Code.SetNoOfCopies(2)');
  assert.equal(run('=Code.GetCopyNo()'), '3');
  assert.equal(run('=Code.GetNoOfCopies()'), '2');
  run('=Code.SetLang("FRA")');
  assert.equal(run('=Code.GetLang()'), 'FRA');
  // pagination par groupe
  assert.equal(run('=Code.GetGroupPageNumber(True, 5)'), '1');
  assert.equal(run('=Code.GetGroupPageNumber(False, 6)'), '2');
  assert.equal(run('=Code.GetGroupPageNumber(True, 9)'), '1');
  assert.equal(run('=Code.IsNewPage("a", "x")'), 'True');
  assert.equal(run('=Code.IsNewPage("a", "x")'), 'False');
  assert.equal(run('=Code.IsNewPage("a", "y")'), 'True');
  assert.equal(run('=Code.IsNewPage("b", "y")'), 'True');
});

test('structures : Select Case, For, While, Do, ElseIf, Exit, tableaux', () => {
  const { run } = withHost(`
Public Function Kind(n As Integer) As String
  Select Case n
    Case 1
      Return "one"
    Case 2, 3
      Return "few"
    Case 4 To 9
      Return "some"
    Case Is >= 10
      Return "many"
    Case Else
      Return "none"
  End Select
End Function
Public Function SumTo(n As Integer) As Integer
  Dim i As Integer
  Dim s As Integer = 0
  For i = 1 To n
    s = s + i
  Next
  Return s
End Function
Public Function CountDown(n As Integer) As String
  Dim r As String = ""
  Dim k As Integer = n
  While k > 0
    r = r & k
    k = k - 1
  End While
  Return r
End Function
Public Function FirstOver(limit As Integer) As Integer
  Dim i As Integer
  For i = 1 To 100
    If i * i > limit Then Exit For
  Next
  Return i
End Function
Public Function Grade(s As Integer) As String
  If s >= 90 Then
    Return "A"
  ElseIf s >= 80 Then
    Return "B"
  Else
    Return "C"
  End If
End Function
Public Function DoLoop() As Integer
  Dim n As Integer = 0
  Do
    n += 2
  Loop While n < 7
  Return n
End Function
Public Function Arr() As String
  Dim a(2) As String
  a(0) = "x"
  a(1) = "y"
  a(2) = "z"
  Dim r As String = ""
  For Each s As String In a
    r = r & s
  Next
  Return r & a.Length
End Function
Public Function NameAssign(x As Integer) As Integer
  NameAssign = x * 2
End Function
Public Function Rec(n As Integer) As Integer
  If n <= 1 Then Return 1
  Return n * Rec(n - 1)
End Function
Public Function OneLine(v As Object) As String
  If v Is Nothing Then Return "nil"
  If v = "" Then Return "empty" Else Return "val"
End Function
`);
  assert.equal(run('=Code.Kind(1)'), 'one');
  assert.equal(run('=Code.Kind(3)'), 'few');
  assert.equal(run('=Code.Kind(6)'), 'some');
  assert.equal(run('=Code.Kind(12)'), 'many');
  assert.equal(run('=Code.Kind(0)'), 'none');
  assert.equal(run('=Code.SumTo(10)'), '55');
  assert.equal(run('=Code.CountDown(4)'), '4321');
  assert.equal(run('=Code.FirstOver(50)'), '8');
  assert.equal(run('=Code.Grade(95) & Code.Grade(85) & Code.Grade(10)'), 'ABC');
  assert.equal(run('=Code.DoLoop()'), '8');
  assert.equal(run('=Code.Arr()'), 'xyz3');
  assert.equal(run('=Code.NameAssign(21)'), '42');
  assert.equal(run('=Code.Rec(5)'), '120');
  assert.equal(run('=Code.OneLine(Nothing)'), 'nil');
  assert.equal(run('=Code.OneLine("")'), 'empty');
  assert.equal(run('=Code.OneLine("z")'), 'val');
});

test('Dictionary, variables Public avec valeur initiale, Const, Fields en paramètre', () => {
  const { run, host } = withHost(`
Shared Dictionary as new System.Collections.Generic.Dictionary(Of String, String)
Public Counter As Integer = 10
Const Sep = "|"
Shared Names = {"Alpha", "Beta", "Gamma"}

Public Function Put(Key as String, V as Object) as Object
  If (Dictionary.ContainsKey(Key)) Then
    Dictionary.remove(Key)
  End If
  Dictionary.add(Key, V)
  Return True
End Function
Public Function Get(Key as String) as Object
  If (Dictionary.ContainsKey(Key)) Then
    Return Dictionary.Item(Key)
  End If
  Return "?"
End Function
Public Function Inc() As Integer
  Counter += 1
  Return Counter
End Function
Public Function Joined() As String
  Dim r As String = ""
  For Each n As String In Names
    r = r & n & Sep
  Next
  Return r
End Function
Public Function Load(fields as Microsoft.ReportingServices.ReportProcessing.ReportObjectModel.Fields)
  Dim fieldName as String
  Dim acc as String = ""
  For Each fieldName In Names
    acc = acc + Cstr(fields(fieldName).Value) + Chr(177)
  Next
  Return acc
End Function
Public Function JoinParts(ByVal sep As String, ByVal ParamArray parts() As Object) As String
  Dim res As String = ""
  For Each p As Object In parts
    If Not p Is Nothing AndAlso Trim(CStr(p)) <> "" Then
      If res <> "" Then res = res & sep
      res = res & Trim(CStr(p))
    End If
  Next
  Return res
End Function
Public Function HdrPart(ByVal Value As Object, ByVal Index As Integer) As String
  If Value Is Nothing Then Return ""
  Dim Parts() As String = CStr(Value).Split("|"c)
  If Index < Parts.Length Then Return Parts(Index)
  Return ""
End Function
`);
  assert.equal(run('=Code.Put("k", "v1")'), 'True');
  assert.equal(run('=Code.Put("k", "v2")'), 'True');
  assert.equal(run('=Code.Get("k")'), 'v2');
  assert.equal(run('=Code.Get("zz")'), '?');
  assert.equal(run('=Code.Inc()'), '11');
  assert.equal(run('=Code.Inc()'), '12');
  assert.equal(run('=Code.Counter'), '12');
  assert.equal(run('=Code.Joined()'), 'Alpha|Beta|Gamma|');
  assert.equal(run('=Code.Load(Fields)', { row: { alpha: 'A', Beta: 'B' } }), 'A±B±±');
  assert.equal(run('=Code.JoinParts(", ", "a", " ", Nothing, " b ")'), 'a, b');
  assert.equal(run('=Code.HdrPart("x|y|z", 1)'), 'y');
  assert.equal(run('=Code.HdrPart("x|y|z", 7)'), '');
  assert.equal(run('=Code.HdrPart(Nothing, 0)'), '');
  host.reset();
  assert.equal(run('=Code.Get("k")'), '?');
  assert.equal(run('=Code.Counter'), '10');
});

test('garde-fous : boucle infinie, récursion, construct non pris en charge, fonction inconnue', () => {
  const host = createCodeHost(`
Public Function Spin() As Integer
  Dim i As Integer = 0
  While True
    i = i + 1
  End While
  Return i
End Function
Public Function Deep(n As Integer) As Integer
  Return Deep(n + 1)
End Function
Public Function WithTry() As Integer
  Try
    Return 1
  Catch ex As Exception
    Return 2
  End Try
End Function
Public Function Fine() As Integer
  Return 7
End Function
Public Function Boom() As Integer
  Throw New Exception("bad")
End Function
`);
  const ctx = (): ExprContext => ({ code: host });
  const spin = evaluate('=Code.Spin()', ctx());
  assert.equal(spin.ok, false);
  assert.match(spin.error ?? '', /Budget/);
  const deep = evaluate('=Code.Deep(1)', ctx());
  assert.equal(deep.ok, false);
  assert.match(deep.error ?? '', /récursion|Budget/);
  const tr = evaluate('=Code.WithTry()', ctx());
  assert.equal(tr.ok, false);
  assert.match(tr.error ?? '', /Try|non prise en charge/);
  assert.deepEqual(host.unsupported.map((u) => u.name), ['WithTry']);
  assert.equal(evaluate('=Code.Fine()', ctx()).text, '7');
  assert.equal(evaluate('=Code.Nope()', ctx()).ok, false);
  assert.match(evaluate('=Code.Nope()', ctx()).error ?? '', /Nope/);
  assert.equal(evaluate('=Code.Boom()', ctx()).ok, false);
  // un bloc incompréhensible ne casse pas la création
  const bad = createCodeHost('Class Foo\n  Inherits Bar\nEnd Class\nPublic Function Ok() As Integer\n Return 1\nEnd Function\nThis is not VB at all (((');
  assert.equal(evaluate('=Code.Ok()', { code: bad }).text, '1');
  assert.ok(bad.errors.length > 0);
  assert.deepEqual(createCodeHost(null).functions, []);
  assert.deepEqual(createCodeHost('').functions, []);
});
