// Environnement d'évaluation + registre des fonctions intégrées.

import type { Culture } from './culture.ts';
import type { Node } from './parser.ts';
import type { ExprContext } from './types.ts';

export interface UserFn {
  name: string;
  params: { name: string; type: string; byRefArray?: boolean; paramArray?: boolean; optional?: boolean }[];
  isSub: boolean;
  returnType: string;
  /** Appel avec des valeurs déjà évaluées. */
  call(args: unknown[], env: Env): unknown;
}

export interface Env {
  ctx: ExprContext;
  cul: Culture;
  row: Record<string, unknown> | undefined;
  rowNumber: number | undefined;
  rows: Record<string, unknown>[] | undefined;
  /** Variables locales (mode Code) — clés en minuscules. */
  locals: Map<string, unknown> | null;
  /** Variables partagées du bloc Code. */
  shared: Map<string, unknown> | null;
  userFns: Map<string, UserFn> | null;
  /** Budget d'instructions restant (mode Code). */
  steps: { n: number } | null;
  /** Profondeur d'appel (récursion). */
  depth: number;
  /** Types déclarés des variables (mode Code), pour la coercition à l'affectation. */
  ltypes: Map<string, string> | null;
  stypes: Map<string, string> | null;
  /** Nom (minuscule) de la fonction en cours et valeur de retour. */
  fnName: string | null;
  ret: { v: unknown; set: boolean } | null;
}

export interface FnDef {
  name: string;
  min: number;
  max: number;
  /** Fonction « eager » : arguments déjà évalués. */
  impl?: (a: unknown[], env: Env) => unknown;
  /** Fonction « lazy » : reçoit les nœuds (agrégats, IIf…). */
  lazy?: (args: Node[], env: Env) => unknown;
}

export const REGISTRY = new Map<string, FnDef>();

export function defFn(name: string, min: number, max: number, impl: (a: unknown[], env: Env) => unknown): void {
  REGISTRY.set(name.toLowerCase(), { name, min, max, impl });
}

export function defLazy(name: string, min: number, max: number, lazy: (args: Node[], env: Env) => unknown): void {
  REGISTRY.set(name.toLowerCase(), { name, min, max, lazy });
}

export function aliasFn(alias: string, target: string): void {
  const d = REGISTRY.get(target.toLowerCase());
  if (!d) throw new Error('alias vers fonction inconnue : ' + target);
  REGISTRY.set(alias.toLowerCase(), d);
}

/** Constantes nommées (vbCrLf, Environment.NewLine…). */
export const CONSTS = new Map<string, unknown>();

export function makeEnv(ctx: ExprContext, cul: Culture): Env {
  return {
    ctx, cul, row: ctx.row, rowNumber: ctx.rowNumber, rows: ctx.rows,
    locals: null, shared: null, userFns: null, steps: null, depth: 0, ltypes: null, stypes: null, fnName: null, ret: null,
  };
}
