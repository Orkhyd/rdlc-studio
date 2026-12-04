import type { DataState, Host, HostEvent, RenderReply, Snippet } from './types';

interface VsCodeApi { postMessage(m: unknown): void; getState(): unknown; setState(s: unknown): void }
declare function acquireVsCodeApi(): VsCodeApi;

export const vscodeApi: VsCodeApi | null = typeof acquireVsCodeApi === 'function' ? acquireVsCodeApi() : null;

export function createVsCodeHost(api: VsCodeApi): Host {
  const listeners = new Set<(e: HostEvent) => void>();
  const pending = new Map<number, { resolve: (v: never) => void; reject: (e: Error) => void }>();
  let seq = 0;

  window.addEventListener('message', (m: MessageEvent) => {
    const d = m.data as { reply?: number; result?: unknown; error?: string; event?: HostEvent };
    if (d.reply !== undefined) {
      const p = pending.get(d.reply);
      pending.delete(d.reply);
      if (!p) return;
      if (d.error !== undefined) p.reject(new Error(d.error));
      else p.resolve(d.result as never);
    } else if (d.event) listeners.forEach((l) => l(d.event!));
  });

  const call = <T>(method: string, params: unknown = {}) =>
    new Promise<T>((resolve, reject) => {
      const id = ++seq;
      pending.set(id, { resolve: resolve as (v: never) => void, reject });
      api.postMessage({ id, method, params });
    });

  return {
    kind: 'vscode',
    open: () => call('open'),
    apply: (ops, label) => call('apply', { ops, label }),
    undo: () => call('undo'),
    redo: () => call('redo'),
    copy: async (ids) => (await call<{ fragments: string[] }>('copy', { ids })).fragments,
    image: (name) => call('image', { name }),
    snippet: (id) => call<Snippet>('snippet', { id }),
    reveal: (id) => call('reveal', { id }),
    text: async () => (await call<{ xml: string }>('text')).xml,
    setText: (xml) => call('setText', { xml }),
    render: () => call<RenderReply>('render'),
    exportFile: (format) => call('export', { format }),
    generateData: (lines) => call<DataState>('data.generate', { lines }),
    importData: (file) => call<DataState>('data.import', file),
    pickData: () => call<DataState | null>('data.pick'),
    setData: (json) => call<DataState>('data.set', { json }),
    saveSidecar: async () => (await call<{ path: string }>('data.save')).path,
    setSettings: (s) => call('settings', s),
    writeClipboard: (text) => call('clipboard.write', { text }),
    readClipboard: async () => (await call<{ text: string }>('clipboard.read')).text,
    sendToAi: async (text, id) => (await call<{ message: string }>('ai', { text, id })).message,
    reports: null,
    openReport: null,
    newReport: null,
    subscribe: (l) => {
      listeners.add(l);
      return () => void listeners.delete(l);
    },
  };
}
