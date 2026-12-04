// Analyseur + évaluateur d'expressions RDL (VB.NET) — TypeScript pur, sans dépendance.
export type {
  ExprValue, ExprContext, CodeHost, EvalResult, Token, TokenType, Diagnostic, ExprMeta, Completion, FunctionDoc,
} from './types.ts';
export { evaluate, isExpression } from './evaluate.ts';
export { createCodeHost } from './code.ts';
export type { CodeHostEx, CodeFunctionInfo } from './code.ts';
export { formatValue } from './format.ts';
export { tokenize, diagnose, complete } from './editor.ts';
export { FUNCTION_DOCS } from './docs.ts';
