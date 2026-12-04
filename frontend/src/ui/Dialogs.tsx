import { useEffect, useMemo, useRef, useState } from 'react';
import { FileCode2, FolderOpen, RefreshCw, Save, Upload } from 'lucide-react';
import { host } from '../host';
import type { ReportFile } from '../host';
import { adoptData, adoptSession, apply, saveSettings } from '../state/actions';
import { fail, set, toast, useStore } from '../state/store';
import { ExprEditor } from './ExprEditor';
import { Modal } from './controls';

export function Dialogs() {
  const dialog = useStore((s) => s.dialog);
  const close = () => set({ dialog: null });
  if (!dialog) return null;
  switch (dialog.kind) {
    case 'expr': return <ExprEditor key={dialog.title + dialog.itemId} title={dialog.title} value={dialog.value} itemId={dialog.itemId} onSave={dialog.onSave} onClose={close} />;
    case 'data': return <DataDialog onClose={close} />;
    case 'open': return <OpenDialog onClose={close} />;
    case 'code': return <CodeDialog onClose={close} />;
    case 'shortcuts': return <Shortcuts onClose={close} />;
  }
}

// ---- sample data -----------------------------------------------------------------------------------------------------

const SOURCE: Record<string, string> = { generated: 'Generated from the layout and its AL source', json: 'JSON file', xml: 'BC dataset XML', xlsx: 'BC dataset XLSX' };

function DataDialog({ onClose }: { onClose: () => void }) {
  const data = useStore((s) => s.data);
  const settings = useStore((s) => s.settings);
  const [json, setJson] = useState(data?.json ?? '');
  const [tab, setTab] = useState<'table' | 'json'>('table');
  const [lines, setLines] = useState(String(settings.lines));
  const file = useRef<HTMLInputElement>(null);
  useEffect(() => setJson(data?.json ?? ''), [data]);
  const dirty = json !== (data?.json ?? '');
  const run = (p: Promise<Parameters<typeof adoptData>[0] | null>, done?: string) =>
    p.then((d) => {
      if (!d) return;
      adoptData(d);
      if (done) toast(done, 'ok');
    }, fail);

  const parsed = useMemo(() => {
    try {
      return JSON.parse(json) as Record<string, unknown>;
    } catch (e) {
      return e instanceof Error ? e.message : 'Invalid JSON';
    }
  }, [json]);

  return (
    <Modal title="Preview data" onClose={onClose} width={980} footer={
      <>
        <button type="button" className="btn" title="Write <layout>.data.json next to the layout; it is then used automatically" onClick={() => host.saveSidecar().then((p) => toast(`Saved ${p}`, 'ok'), fail)}><Save size={14} />Save next to the layout</button>
        <span className="grow" />
        <button type="button" className="btn" onClick={onClose}>Close</button>
        <button type="button" className="btn primary" disabled={!dirty || typeof parsed === 'string'} onClick={() => void run(host.setData(json), 'Data applied.')}>Apply changes</button>
      </>
    }>
      <div className="data-dialog">
        <div className="row wrap">
          <span><b>{SOURCE[data?.source ?? ''] ?? 'No data'}</b>{data?.file && <span className="muted"> {data.file}</span>}</span>
          <span className="grow" />
          <button type="button" className="btn" onClick={() => (host.pickData ? void run(host.pickData(), 'Data loaded.') : file.current?.click())}><Upload size={14} />Use a BC export…</button>
          <input ref={file} type="file" hidden accept=".json,.xml,.xlsx" onChange={(e) => {
            const f = e.target.files?.[0];
            e.target.value = '';
            if (!f) return;
            if (f.name.toLowerCase().endsWith('.xlsx')) {
              const r = new FileReader();
              r.onload = () => void run(host.importData({ name: f.name, base64: String(r.result).split(',')[1] }), `Loaded ${f.name}.`);
              r.readAsDataURL(f);
            } else void f.text().then((text) => run(host.importData({ name: f.name, text }), `Loaded ${f.name}.`));
          }} />
          <label className="inline">Lines <input className="num" type="number" min={1} max={200} value={lines} onChange={(e) => setLines(e.target.value)} onKeyDown={(e) => e.stopPropagation()} /></label>
          <button type="button" className="btn" onClick={() => {
            const n = Math.min(200, Math.max(1, Number(lines) || 5));
            void saveSettings({ lines: n });
            void run(host.generateData(n), 'Sample data generated.');
          }}><RefreshCw size={14} />Generate</button>
        </div>
        <p className="hint">A real dataset gives an exact preview: in Business Central, run the report, choose Send to, then “XML document” or “Excel (data only)”, and load the file here.</p>
        {data && data.notes.length > 0 && <ul className="notes">{data.notes.map((n, i) => <li key={i}>{n}</li>)}</ul>}
        <div className="tabs small">
          <button type="button" className={tab === 'table' ? 'on' : ''} onClick={() => setTab('table')}>Rows</button>
          <button type="button" className={tab === 'json' ? 'on' : ''} onClick={() => setTab('json')}>JSON</button>
          {typeof parsed === 'string' && <span className="bad">{parsed}</span>}
        </div>
        {tab === 'json'
          ? <textarea className="big mono" value={json} spellCheck={false} onChange={(e) => setJson(e.target.value)} onKeyDown={(e) => e.stopPropagation()} />
          : typeof parsed === 'string' ? <p className="empty">The JSON is not valid.</p> : <Grid data={parsed} onEdit={(d) => setJson(JSON.stringify(d, null, 2))} />}
      </div>
    </Modal>
  );
}

function Grid({ data, onEdit }: { data: Record<string, unknown>; onEdit: (d: Record<string, unknown>) => void }) {
  const sets = Object.keys(data).filter((k) => Array.isArray(data[k]));
  const [current, setCurrent] = useState(sets[0]);
  const [q, setQ] = useState('');
  const rows = (data[current] as Record<string, unknown>[] | undefined) ?? [];
  const all = useMemo(() => [...new Set(rows.flatMap((r) => Object.keys(r)))], [rows]);
  const cols = all.filter((c) => !q || c.toLowerCase().includes(q.toLowerCase())).slice(0, 60);
  if (!current) return <p className="empty">No rows.</p>;
  const show = (v: unknown) => (v === null || v === undefined ? '' : typeof v === 'string' && v.length > 120 ? '(image)' : String(v));
  return (
    <div className="grid-wrap">
      <div className="row">
        {sets.length > 1 && <select value={current} onChange={(e) => setCurrent(e.target.value)}>{sets.map((s) => <option key={s}>{s}</option>)}</select>}
        <input value={q} placeholder={`Filter ${all.length} columns`} onChange={(e) => setQ(e.target.value)} onKeyDown={(e) => e.stopPropagation()} />
        <span className="muted">{rows.length} rows{all.length > cols.length ? `, showing ${cols.length} columns` : ''}</span>
      </div>
      <div className="grid-scroll">
        <table>
          <thead><tr><th />{cols.map((c) => <th key={c}>{c}</th>)}</tr></thead>
          <tbody>
            {rows.map((r, i) => (
              <tr key={i}>
                <th>{i + 1}</th>
                {cols.map((c) => {
                  const v = r[c];
                  const text = show(v);
                  return (
                    <td key={c} className={typeof v === 'number' ? 'n' : ''}>
                      {text === '(image)' ? <span className="muted">(image)</span> : (
                        <input defaultValue={text} key={text} aria-label={`${c}, row ${i + 1}`} onKeyDown={(e) => { e.stopPropagation(); if (e.key === 'Enter') e.currentTarget.blur(); }} onBlur={(e) => {
                          const t = e.target.value;
                          if (t === text) return;
                          const next: unknown = t === '' ? null : typeof v === 'number' && !Number.isNaN(Number(t)) ? Number(t) : typeof v === 'boolean' ? t.toLowerCase() === 'true' : t;
                          onEdit({ ...data, [current]: rows.map((x, j) => (j === i ? { ...x, [c]: next } : x)) });
                        }} />
                      )}
                    </td>
                  );
                })}
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </div>
  );
}

// ---- open ------------------------------------------------------------------------------------------------------------------

function OpenDialog({ onClose }: { onClose: () => void }) {
  const current = useStore((s) => s.doc?.info.path ?? '');
  const [folder, setFolder] = useState('');
  const [files, setFiles] = useState<ReportFile[]>([]);
  const [recent, setRecent] = useState<string[]>([]);
  const [sandbox, setSandbox] = useState(false);
  const [q, setQ] = useState('');
  const [busy, setBusy] = useState(false);

  const load = (f?: string) => {
    setBusy(true);
    host.reports!(f).then((r) => {
      setFolder(r.folder);
      setFiles(r.files);
      setRecent(r.recent);
      setSandbox(r.sandbox === true);
    }, fail).finally(() => setBusy(false));
  };
  useEffect(() => load(), []);

  const open = (path: string) => {
    setBusy(true);
    host.openReport!(path.trim().replace(/^"|"$/g, '')).then((s) => {
      adoptSession(s);
      onClose();
    }, fail).finally(() => setBusy(false));
  };

  const words = q.toLowerCase().split(/\s+/).filter(Boolean);
  const shown = files.filter((f) => words.every((w) => (f.folder + ' ' + f.name).toLowerCase().includes(w))).slice(0, 300);
  const isPath = !sandbox && /[\\/]/.test(q) && /\.(rdlc?|al)"?$/i.test(q.trim());
  return (
    <Modal title="Open a report" onClose={onClose} width={720}>
      <div className="open-dialog">
        <input autoFocus value={q} placeholder={sandbox ? 'Search the sample reports' : 'Search, or paste the path of an .rdlc, .rdl or .al file'} spellCheck={false} onChange={(e) => setQ(e.target.value)} onKeyDown={(e) => {
          e.stopPropagation();
          if (e.key === 'Escape') onClose();
          if (e.key === 'Enter' && isPath) open(q);
          else if (e.key === 'Enter' && shown[0]) open(shown[0].path);
        }} />
        {isPath && <button type="button" className="btn primary" disabled={busy} onClick={() => open(q)}>Open this file</button>}
        {!q && recent.length > 0 && (
          <>
            <h3>Recent</h3>
            <div className="file-list short">
              {recent.slice(0, 5).map((r) => <button key={r} type="button" disabled={busy} className={r === current ? 'on' : ''} onClick={() => open(r)}><FileCode2 size={14} /><span>{r.split(/[\\/]/).pop()}</span><small>{r}</small></button>)}
            </div>
          </>
        )}
        {sandbox && host.reset && (
          <div className="row">
            <span className="muted grow">Public sandbox: your edits stay in this browser session and are dropped after 30 minutes of inactivity.</span>
            <button type="button" className="btn" disabled={busy} title="Put the sample reports back as they were" onClick={() => {
              setBusy(true);
              host.reset!().then((s) => { adoptSession(s); onClose(); toast('Samples reset', 'ok'); }, fail).finally(() => setBusy(false));
            }}><RefreshCw size={14} />Reset samples</button>
          </div>
        )}
        {!sandbox && <form className="row" onSubmit={(e) => { e.preventDefault(); load(folder); }}>
          <FolderOpen size={14} />
          <input value={folder} spellCheck={false} aria-label="Folder" onChange={(e) => setFolder(e.target.value)} onKeyDown={(e) => e.stopPropagation()} />
          <button type="submit" className="btn" disabled={busy}>Scan</button>
        </form>}
        <div className="file-list">
          {shown.map((f) => (
            <button key={f.path} type="button" disabled={busy} className={f.path === current ? 'on' : ''} onClick={() => open(f.path)}>
              <FileCode2 size={14} />
              <span>{f.name}</span>
              <small>{f.folder === '.' ? '' : f.folder}</small>
            </button>
          ))}
          {shown.length === 0 && <p className="empty">{busy ? 'Scanning…' : 'No report here.'}</p>}
        </div>
      </div>
    </Modal>
  );
}

// ---- VB code ------------------------------------------------------------------------------------------------------------------

function CodeDialog({ onClose }: { onClose: () => void }) {
  const code = useStore((s) => s.doc?.model.code ?? '');
  const [text, setText] = useState(code);
  const save = () => {
    void apply([{ type: 'report', props: { Code: text } }], 'Edit VB code');
    onClose();
  };
  return (
    <Modal title="VB code of the report" onClose={onClose} width={820} footer={
      <>
        <span className="muted grow">Called from expressions as Code.Function(…)</span>
        <button type="button" className="btn" onClick={onClose}>Cancel</button>
        <button type="button" className="btn primary" disabled={text === code} onClick={save}>Save</button>
      </>
    }>
      <textarea className="big mono" value={text} spellCheck={false} onChange={(e) => setText(e.target.value)} onKeyDown={(e) => {
        e.stopPropagation();
        if (e.key === 'Enter' && e.ctrlKey) save();
        if (e.key === 'Tab' && !e.shiftKey) {
          e.preventDefault();
          const el = e.currentTarget;
          const at = el.selectionStart;
          setText(text.slice(0, at) + '  ' + text.slice(el.selectionEnd));
          requestAnimationFrame(() => el.setSelectionRange(at + 2, at + 2));
        }
      }} />
    </Modal>
  );
}

// ---- shortcuts ------------------------------------------------------------------------------------------------------------------

const KEYS: [string, string][] = [
  ['Double-click, Enter, F2', 'Type in a text box'], ['F4', 'Expression editor'], ['Arrows', 'Move by 1 mm, Shift for 1 cm'], ['Ctrl+drag', 'Copy'], ['Alt while dragging', 'No snapping'],
  ['Shift while dragging', 'Keep the axis (or the table width on a column divider)'], ['Esc', 'Select the container'], ['Tab', 'Next item; next cell while typing'], ['Del', 'Delete, or clear a cell'],
  ['Ctrl+C / X / V', 'Copy, cut, paste (between reports too)'], ['Ctrl+D', 'Duplicate'], ['Ctrl+A', 'Select everything in the container'], ['Ctrl+B / I / U', 'Bold, italic, underline'],
  ['Ctrl+Z / Ctrl+Y', 'Undo, redo'], ['Ctrl+wheel', 'Zoom'], ['Ctrl+0', 'Fit the page'], ['Middle button', 'Pan'],
];

function Shortcuts({ onClose }: { onClose: () => void }) {
  return (
    <Modal title="Keyboard and mouse" onClose={onClose} width={520}>
      <table className="keys"><tbody>{KEYS.map(([k, d]) => <tr key={k}><th>{k}</th><td>{d}</td></tr>)}</tbody></table>
    </Modal>
  );
}
