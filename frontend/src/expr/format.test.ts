/// <reference types="node" />
import assert from 'node:assert/strict';
import test from 'node:test';
import { evaluate, formatValue } from './index.ts';

const NB = ' ';
const f = (v: Parameters<typeof formatValue>[0], fmt: string | null | undefined, c = 'en-US'): string => formatValue(v, fmt, c);

test('formats numériques standard', () => {
  assert.equal(f(1234.5, 'N2'), '1,234.50');
  assert.equal(f(1234.5, 'N2', 'fr-FR'), `1${NB}234,50`);
  assert.equal(f(1234.5, 'N0'), '1,235');
  assert.equal(f(-1234.5, 'N1'), '-1,234.5');
  assert.equal(f(0.5, 'N0'), '1');
  assert.equal(f(1234.5, 'C'), '$1,234.50');
  assert.equal(f(1234.5, 'C', 'fr-FR'), `1${NB}234,50${NB}€`);
  assert.equal(f(-5, 'C'), '-$5.00');
  assert.equal(f(0.256, 'P1'), '25.6%');
  assert.equal(f(0.256, 'P1', 'fr-FR'), `25,6${NB}%`);
  assert.equal(f(0.5, 'P0'), '50%');
  assert.equal(f(42, 'D4'), '0042');
  assert.equal(f(-42, 'D'), '-42');
  assert.equal(f(3.14159, 'F3'), '3.142');
  assert.equal(f(3, 'F2'), '3.00');
  assert.equal(f(1234.5, 'E2'), '1.23E+003');
  assert.equal(f(1234.5, 'G'), '1234.5');
  assert.equal(f(255, 'X'), 'FF');
  assert.equal(f(255, 'x4'), '00ff');
  assert.equal(f(1.005, 'N2'), '1.01');
  assert.equal(f(123456789012, 'N0'), '123,456,789,012');
});

test('masques numériques personnalisés', () => {
  assert.equal(f(1234567.891, '#,##0.00'), '1,234,567.89');
  assert.equal(f(1234567.891, '#,##0.00', 'fr-FR'), `1${NB}234${NB}567,89`);
  assert.equal(f(1.5, '0.##'), '1.5');
  assert.equal(f(1, '0.##'), '1');
  assert.equal(f(0.256, '0%'), '26%');
  assert.equal(f(0.256, '0.0%'), '25.6%');
  assert.equal(f(-5, '#,##0.00;-#,##0.00'), '-5.00');
  assert.equal(f(-5, '0.00;(0.00)'), '(5.00)');
  assert.equal(f(5, '0.00;(0.00)'), '5.00');
  assert.equal(f(0, '0.00;(0.00);"zero"'), 'zero');
  assert.equal(f(-5, '0.00'), '-5.00');
  assert.equal(f(5, '000'), '005');
  assert.equal(f(0, '#'), '');
  assert.equal(f(2.5, "0.0 'kg'"), '2.5 kg');
  assert.equal(f(2.5, '0.0 "kg"'), '2.5 kg');
  assert.equal(f(1234567890, '(###) ###-####'), '(123) 456-7890');
  assert.equal(f(1234567, '#,##0,'), '1,235');
  assert.equal(f(12345, '0.00E+00'), '1.23E+04');
  assert.equal(f(1234.5, '$#,##0.00'), '$1,234.50');
  assert.equal(f(1234.5, '#,##0.00 €'), '1,234.50 €');
  assert.equal(f(3.14159, '00.0'), '03.1');
  assert.equal(f(0.5, '#.##'), '.5');
  assert.equal(f(0.5, '0.00'), '0.50');
  assert.equal(f(1234.5, '0'), '1235');
  assert.equal(f(12, '0 \\m'), '12 m');
  assert.equal(f(-0.001, '0.00'), '0.00');
});

test('dates', () => {
  const d = new Date(2024, 2, 5, 14, 30, 7);
  assert.equal(f(d, 'd'), '3/5/2024');
  assert.equal(f(d, 'd', 'fr-FR'), '05/03/2024');
  assert.equal(f(d, 'D'), 'Tuesday, March 5, 2024');
  assert.equal(f(d, 'D', 'fr-FR'), 'mardi 5 mars 2024');
  assert.equal(f(d, 'yyyy-MM-dd'), '2024-03-05');
  assert.equal(f(d, 'yyyy-MM-dd HH:mm:ss'), '2024-03-05 14:30:07');
  assert.equal(f(d, 'dd/MM/yy'), '05/03/24');
  assert.equal(f(d, 'dd/MM/yyyy', 'fr-FR'), '05/03/2024');
  assert.equal(f(d, 'MMM'), 'Mar');
  assert.equal(f(d, 'MMMM yyyy', 'fr-FR'), 'mars 2024');
  assert.equal(f(d, 'ddd d'), 'Tue 5');
  assert.equal(f(d, 'hh:mm tt'), '02:30 PM');
  assert.equal(f(d, 'h:mm:ss'), '2:30:07');
  assert.equal(f(d, 'g', 'fr-FR'), '05/03/2024 14:30');
  assert.equal(f(d, 'G', 'fr-FR'), '05/03/2024 14:30:07');
  assert.equal(f(d, 't', 'fr-FR'), '14:30');
  assert.equal(f(d, 's'), '2024-03-05T14:30:07');
  assert.equal(f(d, "dd 'de' MMMM", 'fr-FR'), '05 de mars');
  assert.equal(f(d, 'yyyyMMdd'), '20240305');
  assert.equal(f(d, 'MM/dd'), '03/05');
  assert.equal(f('2024-03-05', 'dd/MM/yyyy'), '05/03/2024');
});

test('formats nommés VB et cas limites', () => {
  assert.equal(f(1234.5, 'Currency'), '$1,234.50');
  assert.equal(f(1234.5, 'Fixed'), '1234.50');
  assert.equal(f(1234.5, 'Standard'), '1,234.50');
  assert.equal(f(0.25, 'Percent'), '25%');
  assert.equal(f(1, 'Yes/No'), 'Yes');
  assert.equal(f(0, 'Yes/No'), 'No');
  assert.equal(f(true, 'True/False'), 'True');
  assert.equal(f(new Date(2024, 2, 5), 'Short Date', 'fr-FR'), '05/03/2024');
  assert.equal(f(null, 'N2'), '');
  assert.equal(f(undefined, 'N2'), '');
  assert.equal(f(5, ''), '5');
  assert.equal(f(5, null), '5');
  assert.equal(f(1.5, null, 'fr-FR'), '1,5');
  assert.equal(f('abc', 'N2'), 'abc');
  assert.equal(f('1234.5', 'N2'), '1,234.50');
  assert.equal(f('abc', '>'), 'ABC');
  assert.equal(f(true, null), 'True');
  assert.equal(f(NaN, 'N2'), 'NaN');
});

test('Format / FormatNumber / FormatCurrency / FormatPercent via evaluate', () => {
  const c = { culture: 'en-US' };
  assert.equal(evaluate('=Format(1234.5, "N2")', c).text, '1,234.50');
  assert.equal(evaluate('=Format(Now(), "yyyy")', c).text, String(new Date().getFullYear()));
  assert.equal(evaluate('=FormatNumber(1234.567, 1)', c).text, '1,234.6');
  assert.equal(evaluate('=FormatNumber(-5, 2, -1, -1)', c).text, '(5.00)');
  assert.equal(evaluate('=FormatNumber(0.5, 2, 0)', c).text, '.50');
  assert.equal(evaluate('=FormatCurrency(1234.5)', c).text, '$1,234.50');
  assert.equal(evaluate('=FormatPercent(0.256, 1)', c).text, '25.6%');
  assert.equal(evaluate('=Format("x")', c).text, 'x');
  assert.equal(evaluate('=Format(0.5, "0%")', c).text, '50%');
  assert.equal(evaluate('=Format(1234.5, "N2")', { culture: 'fr-FR' }).text, `1${NB}234,50`);
});
