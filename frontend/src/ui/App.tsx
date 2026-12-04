import { useEffect, useMemo, useRef, useState } from 'react';
import {
  CircleHelp, Code, Columns2, Database, Eye, FolderOpen, Image as ImageIcon, Minus, PanelLeft, PanelRight, PencilRuler, Redo2, Save, Sparkles, Square, Table2, Type, Undo2, ZoomIn, ZoomOut,
} from 'lucide-react';
import { host } from '../host';
import {
  addItem, copySelection, currentCell, deleteSelection, duplicateSelection, editExpression, editText, insertColumn, insertRow, insertionParent, itemOf, layout as currentLayout, listen, mergeRight, nudgeSelection, order, paste, pickImage, redo,
  select, selectParent, selectTrack, selectedItems, sendToAi, setProps, setView, splitCell, start, tableSpot, toggleStyle, undo,
} from '../state/actions';
import { BAND_TAB, containerAt, flatMembers, gridPx } from '../state/layout';
import { fail, get, set, toast, useStore } from '../state/store';
import type { View } from '../state/store';
import { buildValues, parseData } from '../state/values';
import { Canvas, clampZoom } from './Canvas';
import { Dialogs } from './Dialogs';
import { screenRect } from './geometry';
import { Inspector } from './Inspector';
import { LeftPanel } from './LeftPanel';
import { Preview } from './Preview';
import { IconButton, Splitter } from './controls';
import { ValuesContext } from './valuesContext';

export function App() {
  const phase = useStore((s) => s.phase);
  const failure = useStore((s) => s.failure);
  const model = useStore((s) => s.doc?.model);
  const data = useStore((s) => s.data);
  const chosenCulture = useStore((s) => s.settings?.culture ?? '');
  const problem = useStore((s) => s.problem);
  const connected = useStore((s) => s.connected);

  useEffect(() => {
    const off = listen();
    void start();
    return off;
  }, []);
  useShortcuts();

  const computed = useMemo(() => {
    if (!model) return null;
    const layout = currentLayout()!;
    return { model, layout, values: buildValues(model, layout, parseData(data, model), chosenCulture) };
  }, [model, data, chosenCulture]);

  if (phase === 'loading') return <div className="center muted">Opening the report…</div>;
  if (phase === 'failed') {
    return (
      <div className="center">
        <h1>The report cannot be shown</h1>
        <p className="pre">{failure}</p>
        <button type="button" className="btn primary" onClick={() => void start()}>Try again</button>
      </div>
    );
  }
  return (
    <ValuesContext.Provider value={computed}>
      <div className="app">
        <Toolbar />
        {problem && <div className="banner warn"><b>The XML is not a readable report right now.</b> {problem} <span className="muted">The last good version stays on screen.</span></div>}
        {!connected && <div className="banner bad">The local server does not answer. Trying again…</div>}
        {phase === 'empty' ? <Welcome /> : <Workspace />}
        <Dialogs />
        <ContextMenu />
        <Toasts />
      </div>
    </ValuesContext.Provider>
  );
}

function Welcome() {
  return (
    <div className="center">
      <h1>RDLC Studio</h1>
      <p className="muted">Open a Business Central layout to design it.</p>
      <button type="button" className="btn primary" onClick={() => set({ dialog: { kind: 'open' } })}><FolderOpen size={15} />Open a report</button>
    </div>
  );
}

function Workspace() {
  const view = useStore((s) => s.view);
  const showLeft = useStore((s) => s.showLeft);
  const showRight = useStore((s) => s.showRight);
  const leftWidth = useStore((s) => s.leftWidth);
  const rightWidth = useStore((s) => s.rightWidth);
  const ratio = useStore((s) => s.splitRatio);
  const main = useRef<HTMLDivElement>(null);
  const start = useRef(0);
  const panels = view === 'design' || view === 'split';
  return (
    <div className="workspace">
      {panels && showLeft && (
        <>
          <div className="side-panel" style={{ width: leftWidth }}><LeftPanel /></div>
          <Splitter title="Resize the panel" onDrag={(dx, first) => { if (first) start.current = leftWidth; set({ leftWidth: Math.min(480, Math.max(150, start.current + dx)) }); }} />
        </>
      )}
      <div className="main" ref={main}>
        {panels && <div className="pane" style={view === 'split' ? { flex: `${ratio} 1 0` } : undefined}><Canvas /></div>}
        {view === 'split' && <Splitter title="Resize the preview" onDrag={(dx, first) => { if (first) start.current = ratio; set({ splitRatio: Math.min(0.85, Math.max(0.2, start.current + dx / (main.current?.clientWidth ?? 1000))) }); }} />}
        {(view === 'split' || view === 'preview') && <div className="pane" style={view === 'split' ? { flex: `${1 - ratio} 1 0` } : undefined}><Preview /></div>}
        {view === 'xml' && <XmlView />}
      </div>
      {panels && showRight && (
        <>
          <Splitter title="Resize the panel" onDrag={(dx, first) => { if (first) start.current = rightWidth; set({ rightWidth: Math.min(480, Math.max(200, start.current - dx)) }); }} />
          <div className="side-panel" style={{ width: rightWidth }}><Inspector /></div>
        </>
      )}
    </div>
  );
}

// ---- toolbar ------------------------------------------------------------------------------------------------------------

function Toolbar() {
  const doc = useStore((s) => s.doc);
  const view = useStore((s) => s.view);
  const showLeft = useStore((s) => s.showLeft);
  const showRight = useStore((s) => s.showRight);
  const values = useStore((s) => s.values);
  const zoom = useStore((s) => s.zoom);
  const snap = useStore((s) => s.snap);
  const outlines = useStore((s) => s.outlines);
  const source = useStore((s) => s.data?.source);
  const busy = useStore((s) => s.busy);
  if (!doc) return host.openReport ? <div className="toolbar"><IconButton icon={<FolderOpen size={15} />} label="Open" title="Open a report" onClick={() => set({ dialog: { kind: 'open' } })} /></div> : null;
  const views: [View, typeof Eye, string][] = [['design', PencilRuler, 'Design'], ['split', Columns2, 'Design and preview'], ['preview', Eye, 'Preview']];
  if (host.kind === 'web') views.push(['xml', Code, 'XML']);
  const design = view === 'design' || view === 'split';
  return (
    <div className="toolbar" role="toolbar" aria-label="Report">
      <IconButton icon={<PanelLeft size={15} />} title="Outline and data" active={showLeft && design} disabled={!design} onClick={() => set({ showLeft: !showLeft })} />
      {host.openReport && (
        <button type="button" className="doc-name" title={doc.info.path} onClick={() => set({ dialog: { kind: 'open' } })}>
          <FolderOpen size={14} />
          <span>{doc.info.name}</span>
        </button>
      )}
      <i className="sep" />
      <div className="segmented">
        {views.map(([v, Icon, title]) => <IconButton key={v} icon={<Icon size={15} />} title={title} active={view === v} onClick={() => setView(v as 'design')} />)}
      </div>
      <i className="sep" />
      <IconButton icon={<Undo2 size={15} />} title="Undo (Ctrl+Z)" disabled={!doc.info.canUndo} onClick={() => void undo()} />
      <IconButton icon={<Redo2 size={15} />} title="Redo (Ctrl+Y)" disabled={!doc.info.canRedo} onClick={() => void redo()} />
      {design && (
        <>
          <i className="sep" />
          <IconButton icon={<Type size={15} />} title="Add a text box" onClick={() => void addItem('Textbox')} />
          <IconButton icon={<Table2 size={15} />} title="Add a table" onClick={() => void addItem('Tablix', { parent: ['header', 'footer'].includes(insertionParent()) ? 'body' : insertionParent() })} />
          <IconButton icon={<Square size={15} />} title="Add a rectangle" onClick={() => void addItem('Rectangle')} />
          <IconButton icon={<Minus size={15} />} title="Add a line" onClick={() => void addItem('Line')} />
          <IconButton icon={<ImageIcon size={15} />} title="Add an image" onClick={() => pickImage()} />
          <i className="sep" />
          <IconButton icon={<span className="txt">{values ? '123' : 'fx'}</span>} title={values ? 'Showing sample values: click for expressions' : 'Showing expressions: click for sample values'} active={values} onClick={() => set({ values: !values })} />
          <IconButton icon={<span className="txt dashed" />} title="Outline every item" active={outlines} onClick={() => set({ outlines: !outlines })} />
          <IconButton icon={<span className="txt magnet">⌗</span>} title="Snap to the grid and to other items (Alt to bypass)" active={snap} onClick={() => set({ snap: !snap })} />
        </>
      )}
      <span className="grow" />
      {busy > 0 && <span className="muted small-text">Saving…</span>}
      {host.kind === 'web' && doc.info.dirty && <Save size={14} className="muted" />}
      <IconButton icon={<Database size={15} />} label={source === 'generated' ? 'Sample data' : source ? 'BC data' : 'Data'} title="Data used for the preview" onClick={() => set({ dialog: { kind: 'data' } })} />
      <IconButton icon={<Sparkles size={15} />} title="Send the report or the selection to your AI assistant" onClick={() => void sendToAi()} />
      {design && (
        <>
          <i className="sep" />
          <IconButton icon={<ZoomOut size={15} />} title="Zoom out" onClick={() => set({ zoom: clampZoom(zoom / 1.15) })} />
          <button type="button" className="zoom" title="Fit the page (Ctrl+0)" onClick={fitPage}>{Math.round(zoom * 100)}%</button>
          <IconButton icon={<ZoomIn size={15} />} title="Zoom in" onClick={() => set({ zoom: clampZoom(zoom * 1.15) })} />
        </>
      )}
      <IconButton icon={<CircleHelp size={15} />} title="Keyboard and mouse" onClick={() => set({ dialog: { kind: 'shortcuts' } })} />
      <IconButton icon={<PanelRight size={15} />} title="Properties" active={showRight && design} disabled={!design} onClick={() => set({ showRight: !showRight })} />
    </div>
  );
}

export function fitPage() {
  const l = currentLayout();
  const el = document.querySelector('[data-canvas]');
  if (l && el) set({ zoom: clampZoom(Math.min(2, (el.clientWidth - 70) / Math.max(200, l.width))) });
}

// ---- keyboard --------------------------------------------------------------------------------------------------------------

function useShortcuts() {
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      const t = e.target as HTMLElement;
      const s = get();
      if (s.dialog || s.editing || t.matches('input, textarea, select, [contenteditable="true"]')) return;
      if (s.phase !== 'ready') return;
      const mod = e.ctrlKey || e.metaKey;
      const k = e.key.toLowerCase();
      const sel = selectedItems();
      const did = () => e.preventDefault();

      if (mod && k === 'z' && !e.shiftKey) { if (host.kind === 'web') { did(); void undo(); } return; }
      if (mod && (k === 'y' || (k === 'z' && e.shiftKey))) { if (host.kind === 'web') { did(); void redo(); } return; }
      if (s.view === 'xml' || s.view === 'preview') return;
      if (mod && k === 'c') { did(); void copySelection(); return; }
      if (mod && k === 'x') { did(); void copySelection(true); return; }
      if (mod && k === 'v') { did(); void paste(); return; }
      if (mod && k === 'd') { did(); duplicateSelection(); return; }
      if (mod && k === 'b') { did(); toggleStyle('FontWeight', 'Bold', 'Normal'); return; }
      if (mod && k === 'i') { did(); toggleStyle('FontStyle', 'Italic', 'Normal'); return; }
      if (mod && k === 'u') { did(); toggleStyle('TextDecoration', 'Underline', 'None'); return; }
      if (mod && k === '0') { did(); fitPage(); return; }
      if (mod && (k === '+' || k === '=')) { did(); set({ zoom: clampZoom(s.zoom * 1.15) }); return; }
      if (mod && k === '-') { did(); set({ zoom: clampZoom(s.zoom / 1.15) }); return; }
      if (mod && k === 'a') {
        did();
        const l = currentLayout();
        const parent = sel[0]?.parent ?? insertionParent();
        const cell = currentCell();
        if (l && cell && sel[0]?.inCell) select(l.list.filter((n) => n.cell?.tablix === cell.tablix && n.cell.area === 'body').map((n) => n.id));
        else if (l) select(l.list.filter((n) => n.item.parent === parent && !n.item.inCell).map((n) => n.id));
        return;
      }
      if (mod) return;
      if (e.key === 'Delete' || e.key === 'Backspace') { did(); void deleteSelection(); return; }
      if (e.key === 'Escape') { did(); if (s.menu) set({ menu: null }); else selectParent(); return; }
      if ((e.key === 'Enter' || e.key === 'F2') && sel.length === 1 && sel[0].type === 'Textbox') {
        // A focused button keeps its Enter.
        if (e.key === 'Enter' && t.matches('button, [role="button"], a')) return;
        did();
        editText(sel[0].id);
        return;
      }
      if (e.key === 'F4' && sel.length === 1) { did(); editExpression(sel[0].id); return; }
      if (e.key === 'Tab' && t.matches('[data-canvas]')) {
        const l = currentLayout();
        if (!l || l.list.length === 0) return;
        did();
        const i = l.list.findIndex((n) => n.id === s.selection[0]);
        select([l.list[(i + (e.shiftKey ? l.list.length - 1 : 1)) % l.list.length].id], true);
        return;
      }
      if (e.key.startsWith('Arrow') && sel.length > 0 && !t.closest('.panel, .toolbar')) {
        const step = gridPx(s.doc!.model.unit) * (e.shiftKey ? 10 : 1) * (e.altKey ? 0.1 : 1);
        const cell = currentCell();
        if (sel[0].inCell && cell) {
          did();
          moveCell(cell, e.key);
          return;
        }
        did();
        nudgeSelection(e.key === 'ArrowLeft' ? -step : e.key === 'ArrowRight' ? step : 0, e.key === 'ArrowUp' ? -step : e.key === 'ArrowDown' ? step : 0);
      }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, []);
}

function moveCell(c: { tablix: string; row: number; col: number; colSpan: number }, key: string) {
  const l = currentLayout();
  if (!l) return;
  const row = c.row + (key === 'ArrowUp' ? -1 : key === 'ArrowDown' ? 1 : 0);
  const col = key === 'ArrowLeft' ? c.col - 1 : key === 'ArrowRight' ? c.col + c.colSpan : c.col;
  for (const k of l.cells.values()) {
    if (k.tablix !== c.tablix || k.row !== row || col < k.col || col >= k.col + k.colSpan) continue;
    const n = l.list.find((x) => x.cell?.tablix === k.tablix && x.cell.row === k.row && x.cell.col === k.col);
    select([n?.id ?? k.id], true);
    return;
  }
}

// ---- context menu --------------------------------------------------------------------------------------------------------------

function ContextMenu() {
  const menu = useStore((s) => s.menu);
  const track = useStore((s) => s.track);
  const ref = useRef<HTMLDivElement>(null);
  const [pos, setPos] = useState({ x: 0, y: 0 });
  useEffect(() => {
    if (!menu) return;
    const r = ref.current!.getBoundingClientRect();
    setPos({ x: Math.max(4, Math.min(menu.x, window.innerWidth - r.width - 6)), y: Math.max(4, Math.min(menu.y, window.innerHeight - r.height - 6)) });
    const close = (e: Event) => !ref.current?.contains(e.target as Node) && set({ menu: null });
    window.addEventListener('pointerdown', close, true);
    window.addEventListener('blur', close);
    return () => {
      window.removeEventListener('pointerdown', close, true);
      window.removeEventListener('blur', close);
    };
  }, [menu]);
  if (!menu) return null;
  const items = selectedItems();
  const one = items.length === 1 ? items[0] : null;
  const free = items.some((i) => !i.inCell);
  const cell = currentCell();
  // A header cell: the rows (or columns) it stands for.
  const spot = cell ? null : tableSpot();
  const tab = cell ? itemOf(cell.tablix) : undefined;
  const grouped = !!cell && !!tab?.tablix && flatMembers(tab.tablix.rowMembers).some(({ m }) => m.group && cell.row >= m.first && cell.row < m.first + m.count);
  const go = (f: () => void) => () => {
    set({ menu: null });
    f();
  };
  const entry = (label: string, f: () => void, key = '', disabled = false) => <button key={label} type="button" disabled={disabled} onClick={go(f)}><span>{label}</span>{key && <kbd>{key}</kbd>}</button>;
  const pasteHere = () => {
    const sheet = document.querySelector('.sheet');
    const l = currentLayout();
    if (!sheet || !l) return void paste();
    const z = get().zoom;
    const r = screenRect(sheet, z);
    const x = (menu.x - r.left) / z;
    const y = (menu.y - r.top) / z;
    const onCell = cell && !free ? `${cell.tablix}@${cell.row},${cell.col}` : null;
    if (onCell && one && one.type !== 'Rectangle') return void paste({ parent: onCell, x: 0, y: 0 });
    const c = containerAt(l, x, y, new Set());
    void paste(c ? { parent: c.id, x: Math.max(0, x - c.x), y: Math.max(0, y - c.y - (y < c.y ? BAND_TAB : 0)) } : undefined);
  };
  return (
    <div className="popover menu context" ref={ref} style={{ left: pos.x, top: pos.y }} role="menu">
      {one?.type === 'Textbox' && entry('Edit text', () => editText(one.id), 'F2')}
      {(one?.type === 'Textbox' || one?.type === 'Image') && entry('Edit expression', () => editExpression(one.id), 'F4')}
      {items.length > 0 && !track && (
        <>
          {entry('Send to AI assistant', () => void sendToAi())}
          {entry('Show XML', () => void host.reveal(items[0].id).catch(fail))}
          <hr />
          {entry('Cut', () => void copySelection(true), 'Ctrl+X', !free)}
          {entry('Copy', () => void copySelection(), 'Ctrl+C')}
        </>
      )}
      {!track && entry('Paste here', pasteHere, 'Ctrl+V')}
      {items.length > 0 && !track && (
        <>
          {entry('Duplicate', duplicateSelection, 'Ctrl+D', !free)}
          {entry(free ? 'Delete' : 'Clear', () => void deleteSelection(), 'Del')}
          {one?.hidden?.toLowerCase() === 'true' ? entry('Show', () => void setProps([one.id], { Hidden: null }, 'Show')) : entry('Hide', () => void setProps(items.map((i) => i.id), { Hidden: 'true' }, 'Hide'))}
          {free && <hr />}
          {free && entry('Bring to front', () => order('front'))}
          {free && entry('Send to back', () => order('back'))}
        </>
      )}
      {spot && (
        <>
          <hr />
          {spot.area === 'row' ? (
            <>
              {entry('Insert row above', () => insertRow('above'))}
              {entry('Insert row below', () => insertRow('below'))}
              {entry(spot.rowSpan > 1 ? `Select rows ${spot.row + 1}-${spot.row + spot.rowSpan}` : `Select row ${spot.row + 1}`, () => selectTrack({ tablix: spot.tablix, axis: 'row', index: spot.row, count: spot.rowSpan }))}
            </>
          ) : (
            <>
              {entry('Insert column left', () => insertColumn('before'))}
              {entry('Insert column right', () => insertColumn('after'))}
              {entry(spot.colSpan > 1 ? `Select columns ${spot.col + 1}-${spot.col + spot.colSpan}` : `Select column ${spot.col + 1}`, () => selectTrack({ tablix: spot.tablix, axis: 'col', index: spot.col, count: spot.colSpan }))}
            </>
          )}
          {entry('Select table', () => select([spot.tablix]))}
        </>
      )}
      {cell && (
        <>
          <hr />
          {(!track || track.axis === 'col') && entry('Insert column left', () => insertColumn('before'))}
          {(!track || track.axis === 'col') && entry('Insert column right', () => insertColumn('after'))}
          {(!track || track.axis === 'row') && entry('Insert row above', () => insertRow('above'))}
          {(!track || track.axis === 'row') && entry('Insert row below', () => insertRow('below'))}
          {grouped && (!track || track.axis === 'row') && entry('Insert row above the group', () => insertRow('outsideAbove'))}
          {grouped && (!track || track.axis === 'row') && entry('Insert row below the group', () => insertRow('outsideBelow'))}
          {!track && entry(items.length > 1 ? 'Merge cells' : 'Merge with next cell', mergeRight)}
          {!track && cell.colSpan > 1 && entry('Split cell', splitCell)}
          <hr />
          {(!track || track.axis === 'col') && entry('Delete column', () => { set({ track: { tablix: cell.tablix, axis: 'col', index: track?.index ?? cell.col, count: track?.count ?? cell.colSpan } }); void deleteSelection(); })}
          {(!track || track.axis === 'row') && entry('Delete row', () => { set({ track: { tablix: cell.tablix, axis: 'row', index: track?.index ?? cell.row, count: track?.count ?? 1 } }); void deleteSelection(); })}
          {entry('Select table', () => select([cell.tablix]))}
        </>
      )}
      {items.length === 0 && !cell && (
        <>
          <hr />
          {entry('Add text box', () => addHere(menu, 'Textbox'))}
          {entry('Add table', () => addHere(menu, 'Tablix'))}
          {entry('Add rectangle', () => addHere(menu, 'Rectangle'))}
          {entry('Add line', () => addHere(menu, 'Line'))}
          {entry('Add image', () => addHere(menu, 'Image'))}
        </>
      )}
    </div>
  );
}

function addHere(menu: { x: number; y: number }, type: string) {
  const sheet = document.querySelector('.sheet');
  const l = currentLayout();
  if (!sheet || !l) return;
  const z = get().zoom;
  const r = screenRect(sheet, z);
  const x = (menu.x - r.left) / z;
  const y = (menu.y - r.top) / z;
  const c = containerAt(l, x, y, new Set());
  const g = gridPx(get().doc!.model.unit);
  if (c && type === 'Image') pickImage({ parent: c.id, x: Math.max(0, Math.round((x - c.x) / g) * g), y: Math.max(0, Math.round((y - c.y) / g) * g) });
  else if (c) void addItem(type, { parent: c.id, x: Math.max(0, Math.round((x - c.x) / g) * g), y: Math.max(0, Math.round((y - c.y) / g) * g) });
}

function Toasts() {
  const toasts = useStore((s) => s.toasts);
  return (
    <div className="toasts" aria-live="polite">
      {toasts.map((t) => <div key={t.id} className={`toast ${t.kind}`} role={t.kind === 'error' ? 'alert' : undefined} onClick={() => set((s) => ({ toasts: s.toasts.filter((x) => x.id !== t.id) }))}>{t.text}</div>)}
    </div>
  );
}

// ---- XML view (web only: VS Code has its own editor) -----------------------------------------------------------------------------------

function XmlView() {
  const hash = useStore((s) => s.doc?.model.hash);
  const selection = useStore((s) => s.selection);
  const [text, setText] = useState('');
  const [saved, setSaved] = useState('');
  const area = useRef<HTMLTextAreaElement>(null);
  useEffect(() => {
    host.text().then((x) => {
      setText(x);
      setSaved(x);
    }, fail);
  }, [hash]);
  const id = selection[0];
  useEffect(() => {
    if (!id || !saved) return;
    host.snippet(id).then((s) => {
      const el = area.current;
      if (!el) return;
      // Text areas count line ends as one character.
      const before = saved.slice(0, s.start).replace(/\r\n/g, '\n').length;
      const len = saved.slice(s.start, s.end).replace(/\r\n/g, '\n').length;
      el.focus();
      el.setSelectionRange(before, before + len);
      const line = parseFloat(getComputedStyle(el).lineHeight);
      el.scrollTop = Math.max(0, (s.startLine - 4) * line);
    }, () => undefined);
  }, [id, saved]);
  const plain = saved.replace(/\r\n/g, '\n');
  const dirty = text.replace(/\r\n/g, '\n') !== plain;
  const save = () => host.setText(saved.includes('\r\n') ? text.replace(/\r?\n/g, '\r\n') : text.replace(/\r\n/g, '\n')).then(() => toast('Saved.', 'ok'), fail);
  return (
    <div className="xml-view">
      <div className="pane-bar">
        <span className="muted">{id ? `Showing ${id}` : 'The whole layout'}</span>
        <span className="grow" />
        <button type="button" className="btn small" disabled={!dirty} onClick={() => setText(saved)}>Revert</button>
        <button type="button" className="btn small primary" disabled={!dirty} onClick={() => void save()}>Save</button>
      </div>
      <textarea ref={area} className="mono" value={text} spellCheck={false} wrap="off" onChange={(e) => setText(e.target.value)} onKeyDown={(e) => {
        e.stopPropagation();
        if (e.key === 's' && (e.ctrlKey || e.metaKey)) {
          e.preventDefault();
          if (dirty) void save();
        }
      }} />
    </div>
  );
}
