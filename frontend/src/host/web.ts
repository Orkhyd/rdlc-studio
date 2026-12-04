import type { DataState, Host, HostEvent, RenderReply, Session, Snippet } from './types';

// The page is served by the local server itself. The token (in the URL on first load) keeps other web pages out.
const token = (() => {
  const url = new URL(location.href);
  const t = url.searchParams.get('token');
  if (t) {
    sessionStorage.setItem('rdlc-token', t);
    url.searchParams.delete('token');
    history.replaceState(null, '', url);
  }
  return t ?? sessionStorage.getItem('rdlc-token') ?? '';
})();

async function rpc<T>(method: string, params: unknown = {}): Promise<T> {
  let res: Response;
  try {
    res = await fetch('/rpc/' + method, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', 'X-Rdlc-Token': token },
      body: JSON.stringify(params),
    });
  } catch {
    throw new Error('The local server is not reachable. Start it again and retry.');
  }
  const text = await res.text();
  const body = text ? JSON.parse(text) : null;
  if (!res.ok) throw new Error(body?.error ?? `The server answered ${res.status}.`);
  return body as T;
}

const listeners = new Set<(e: HostEvent) => void>();
const emit = (e: HostEvent) => listeners.forEach((l) => l(e));
let source: EventSource | null = null;

function connect() {
  source = new EventSource('/events?token=' + encodeURIComponent(token));
  source.onopen = () => emit({ type: 'connection', ok: true });
  source.onerror = () => emit({ type: 'connection', ok: false });
  source.onmessage = (m) => emit(JSON.parse(m.data) as HostEvent);
}

function download(name: string, mime: string, base64: string) {
  const bytes = Uint8Array.from(atob(base64), (c) => c.charCodeAt(0));
  const url = URL.createObjectURL(new Blob([bytes], { type: mime }));
  const a = document.createElement('a');
  a.href = url;
  a.download = name;
  a.click();
  setTimeout(() => URL.revokeObjectURL(url), 10_000);
}

const MIME: Record<string, string> = {
  pdf: 'application/pdf',
  png: 'image/png',
  docx: 'application/vnd.openxmlformats-officedocument.wordprocessingml.document',
  xlsx: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet',
};

let reportName = 'report';

export function createWebHost(): Host {
  const remember = (s: Session) => {
    if (s.doc) reportName = s.doc.info.name.replace(/\.rdlc?$/i, '');
    return s;
  };
  return {
    kind: 'web',
    open: async () => remember(await rpc<Session>('open')),
    apply: (ops, label) => rpc('apply', { ops, label }),
    undo: () => rpc('undo'),
    redo: () => rpc('redo'),
    copy: async (ids) => (await rpc<{ fragments: string[] }>('copy', { ids })).fragments,
    image: (name) => rpc('image', { name }),
    snippet: (id) => rpc<Snippet>('snippet', { id }),
    reveal: async (id) => emit({ type: 'command', name: 'xml:' + id }),
    text: async () => (await rpc<{ xml: string }>('text')).xml,
    setText: (xml) => rpc('setText', { xml }),
    render: () => rpc<RenderReply>('render'),
    exportFile: async (format) => {
      const r = await rpc<RenderReply>('export', { format });
      if (!r.ok) throw new Error(r.errors[0]?.message ?? 'The report could not be rendered.');
      r.files.forEach((f, i) => download(`${reportName}${r.files.length > 1 ? '-' + (i + 1) : ''}.${format}`, MIME[format], f));
    },
    generateData: (lines) => rpc<DataState>('data.generate', { lines }),
    importData: (file) => rpc<DataState>('data.import', file),
    pickData: null,
    setData: (json) => rpc<DataState>('data.set', { json }),
    saveSidecar: async () => (await rpc<{ path: string }>('data.save')).path,
    setSettings: (s) => rpc('settings', s),
    writeClipboard: (text) => navigator.clipboard.writeText(text),
    readClipboard: () => navigator.clipboard.readText(),
    sendToAi: null,
    reports: (folder) => rpc('reports', { folder }),
    reset: async () => remember(await rpc<Session>('reset')),
    openReport: async (path) => remember(await rpc<Session>('openReport', { path })),
    newReport: async (path, alPath) => remember(await rpc<Session>('newReport', { path, alPath })),
    subscribe: (l) => {
      listeners.add(l);
      if (!source) connect();
      return () => void listeners.delete(l);
    },
  };
}
