// Types publics du module d'expressions RDL.

export type ExprValue = string | number | boolean | Date | null | undefined | Uint8Array;

export interface CodeHost {
  /** Appelle une fonction du bloc <Code> (ou lit une variable publique). `ctx` est facultatif (culture). */
  call(name: string, args: ExprValue[], ctx?: ExprContext): ExprValue;
}

export interface ExprContext {
  /** Ligne courante (clés insensibles à la casse). */
  row?: Record<string, unknown>;
  /** Lignes du scope courant (agrégats sans scope). */
  rows?: Record<string, unknown>[];
  /** Par nom de groupe / Tablix / dataset. */
  scopes?: Record<string, Record<string, unknown>[]>;
  datasets?: Record<string, Record<string, unknown>[]>;
  parameters?: Record<string, unknown>;
  parameterLabels?: Record<string, unknown>;
  /** PageNumber, TotalPages, ReportName, ExecutionTime, OverallPageNumber, RenderFormat.Name… */
  globals?: Record<string, unknown>;
  /** UserID, Language */
  user?: Record<string, unknown>;
  reportItems?: (name: string) => unknown;
  variables?: Record<string, unknown>;
  /** Fonctions de Code.* */
  code?: CodeHost;
  culture?: 'fr-FR' | 'en-US' | string;
  /** Numéro (1-based) de la ligne courante dans son scope. */
  rowNumber?: number;
}

export interface EvalResult {
  ok: boolean;
  value?: ExprValue;
  text: string;
  error?: string;
}

export type TokenType =
  | 'keyword' | 'function' | 'field' | 'parameter' | 'global' | 'code' | 'string' | 'number'
  | 'operator' | 'punct' | 'comment' | 'ident' | 'ws' | 'error';

export interface Token {
  type: TokenType;
  start: number;
  end: number;
  text: string;
}

export interface Diagnostic {
  start: number;
  end: number;
  message: string;
  severity: 'error' | 'warning';
}

export interface ExprMeta {
  fields: { name: string; type?: string; dataset?: string }[];
  parameters: string[];
  datasets: string[];
  scopes?: string[];
  codeFunctions: { name: string; params: string[] }[];
  reportItems: string[];
}

export interface Completion {
  label: string;
  insert: string;
  kind: 'field' | 'parameter' | 'global' | 'function' | 'code' | 'keyword' | 'dataset' | 'reportItem';
  detail?: string;
  doc?: string;
  /** Position du curseur après insertion, mesurée depuis le début de `insert`. */
  cursorOffset?: number;
}

export interface FunctionDoc {
  name: string;
  category: 'Text' | 'Date' | 'Math' | 'Logic' | 'Aggregate' | 'Conversion' | 'Inspection' | 'Lookup' | 'Other';
  signature: string;
  doc: string;
  example: string;
}
