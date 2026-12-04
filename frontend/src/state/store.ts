import { useSyncExternalStore } from 'react';
import type { DataState, DocState, RenderReply, Settings } from '../host';
import type { Box } from './layout';

export type View = 'split' | 'design' | 'preview' | 'xml';
export type LeftTab = 'outline' | 'fields' | 'issues';

export interface TrackSel { tablix: string; axis: 'row' | 'col'; index: number; count: number }

export interface Toast { id: number; kind: 'info' | 'error' | 'ok'; text: string }

/** A drag in progress: where the dragged items would land (canvas px). */
export interface Drag {
  kind: 'move' | 'resize';
  boxes: Record<string, Box>;
  /** Container the items would move into. */
  parent?: string;
  guides: { axis: 'x' | 'y'; at: number; from: number; to: number }[];
}

export interface Menu { x: number; y: number; target: string | null }

export interface State {
  phase: 'loading' | 'ready' | 'empty' | 'failed';
  failure?: string;
  doc: DocState | null;
  data: DataState | null;
  settings: Settings;
  /** The text stopped being a readable report (someone is mid edit): last good design stays visible. */
  problem: string | null;
  connected: boolean;

  selection: string[];
  /** Whole row/column selected through its handle. */
  track: TrackSel | null;
  editing: string | null;
  drag: Drag | null;
  hover: string | null;

  view: View;
  leftTab: LeftTab;
  showLeft: boolean;
  showRight: boolean;
  zoom: number;
  previewZoom: number | 'fit';
  values: boolean;
  outlines: boolean;
  snap: boolean;
  splitRatio: number;
  leftWidth: number;
  rightWidth: number;

  render: RenderReply | null;
  rendering: boolean;
  renderStale: boolean;

  menu: Menu | null;
  dialog: null | { kind: 'expr'; title: string; value: string; onSave: (v: string) => void; itemId?: string } | { kind: 'data' } | { kind: 'open' } | { kind: 'code' } | { kind: 'shortcuts' };
  toasts: Toast[];
  busy: number;
}

const PREFS = ['view', 'leftTab', 'showLeft', 'showRight', 'zoom', 'values', 'outlines', 'snap', 'splitRatio', 'leftWidth', 'rightWidth', 'previewZoom'] as const;

function readPrefs(): Partial<State> {
  try {
    return JSON.parse(localStorage.getItem('rdlc-prefs') ?? '{}') as Partial<State>;
  } catch {
    return {};
  }
}

const narrow = window.innerWidth < 1100;

let state: State = {
  phase: 'loading',
  doc: null,
  data: null,
  settings: { lines: 5, culture: '' },
  problem: null,
  connected: true,
  selection: [],
  track: null,
  editing: null,
  drag: null,
  hover: null,
  view: 'split',
  leftTab: 'outline',
  showLeft: !narrow,
  showRight: true,
  zoom: 1,
  previewZoom: 'fit',
  values: true,
  outlines: true,
  snap: true,
  splitRatio: 0.56,
  leftWidth: 230,
  rightWidth: 270,
  render: null,
  rendering: false,
  renderStale: false,
  menu: null,
  dialog: null,
  toasts: [],
  busy: 0,
  ...readPrefs(),
};

const listeners = new Set<() => void>();

export const get = () => state;

export function set(patch: Partial<State> | ((s: State) => Partial<State>)) {
  const p = typeof patch === 'function' ? patch(state) : patch;
  state = { ...state, ...p };
  if (PREFS.some((k) => k in p)) {
    try {
      localStorage.setItem('rdlc-prefs', JSON.stringify(Object.fromEntries(PREFS.map((k) => [k, state[k]]))));
    } catch {
      // storage may be unavailable; preferences are a convenience
    }
  }
  listeners.forEach((l) => l());
}

export function subscribe(l: () => void) {
  listeners.add(l);
  return () => void listeners.delete(l);
}

export function useStore<T>(select: (s: State) => T): T {
  return useSyncExternalStore(subscribe, () => select(state));
}

let toastId = 0;
export function toast(text: string, kind: Toast['kind'] = 'info') {
  const id = ++toastId;
  set((s) => ({ toasts: [...s.toasts.slice(-2), { id, kind, text }] }));
  setTimeout(() => set((s) => ({ toasts: s.toasts.filter((t) => t.id !== id) })), kind === 'error' ? 7000 : 2800);
}

export const fail = (e: unknown) => toast(e instanceof Error ? e.message : String(e), 'error');
