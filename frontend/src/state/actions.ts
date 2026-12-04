import { host } from '../host';
import type { DataState, DocState, ItemModel, Op, Session, Settings } from '../host';
import { buildLayout, gridPx, originOf, textOf, union } from './layout';
import type { Box, Layout } from './layout';
import { fail, get, set, toast } from './store';
import type { TrackSel } from './store';

// ---- derived layout -------------------------------------------------------------------------------------------

let layoutFor: { hash: unknown; layout: Layout } | null = null;
export function layout(): Layout | null {
  const doc = get().doc;
  if (!doc) return null;
  if (layoutFor?.hash !== doc.model) layoutFor = { hash: doc.model, layout: buildLayout(doc.model) };
  return layoutFor.layout;
}

export const itemOf = (id: string): ItemModel | undefined => layout()?.nodes.get(id)?.item;

// ---- rendering: one at a time, only the latest request matters ---------------------------------------------------

let renderWanted = false;
let renderTimer: ReturnType<typeof setTimeout> | undefined;
let renderLoop = false;

export function requestRender(delay = 250) {
  clearTimeout(renderTimer);
  set({ renderStale: true });
  if (get().view !== 'split' && get().view !== 'preview') return;
  renderTimer = setTimeout(() => {
    renderWanted = true;
    void runRenders();
  }, delay);
}

async function runRenders() {
  if (renderLoop) return;
  renderLoop = true;
  set({ rendering: true });
  try {
    while (renderWanted) {
      renderWanted = false;
      try {
        const render = await host.render();
        set({ render, renderStale: renderWanted });
      } catch (e) {
        set({ render: { ok: false, durationMs: 0, format: 'PDF', files: [], warnings: [], errors: [{ message: e instanceof Error ? e.message : String(e) }] }, renderStale: false });
      }
    }
  } finally {
    renderLoop = false;
    set({ rendering: false });
  }
}

// ---- session ------------------------------------------------------------------------------------------------------

export function adoptSession(s: Session) {
  set({
    phase: s.doc ? 'ready' : 'empty',
    failure: undefined,
    doc: s.doc,
    data: s.data,
    settings: s.settings,
    problem: s.problem ?? null,
    selection: [],
    track: null,
    editing: null,
    drag: null,
    render: null,
  });
  if (s.doc) requestRender(0);
}

export async function start() {
  try {
    adoptSession(await host.open());
  } catch (e) {
    set({ phase: 'failed', failure: e instanceof Error ? e.message : String(e) });
  }
}

function adoptDoc(doc: DocState) {
  layoutFor = null;
  set({ doc, problem: null, phase: 'ready', drag: null });
  const l = layout()!;
  const alive = (id: string) => l.nodes.has(id) || l.cells.has(id) || l.bands.some((b) => b.id === id);
  set((s) => ({
    selection: s.selection.filter(alive),
    track: s.track && l.nodes.has(s.track.tablix) ? s.track : null,
    editing: s.editing && alive(s.editing) ? s.editing : null,
    hover: null,
  }));
}

export function listen() {
  return host.subscribe((e) => {
    switch (e.type) {
      case 'doc': {
        const same = get().doc?.model.hash === e.doc.model.hash;
        adoptDoc(e.doc);
        if (!same) requestRender(e.reason === 'external' ? 350 : 200);
        if (e.reason === 'external' && !same && host.kind === 'web') toast('Reloaded: the file changed on disk.');
        break;
      }
      case 'data':
        set({ data: e.data });
        requestRender(50);
        break;
      case 'problem':
        set({ problem: e.message });
        break;
      case 'select':
        if (layout()?.nodes.has(e.id) || ['header', 'body', 'footer'].includes(e.id)) set({ selection: [e.id], track: null });
        break;
      case 'connection': {
        const was = get().connected;
        set({ connected: e.ok });
        if (e.ok && !was) void start();
        break;
      }
      case 'command':
        runCommand(e.name);
        break;
    }
  });
}

function runCommand(name: string) {
  if (name.startsWith('xml:')) {
    set({ view: 'xml' });
    if (name.length > 4) set({ selection: [name.slice(4)] });
  } else if (name === 'render') requestRender(0);
  else if (name === 'delete') void deleteSelection();
  else if (name === 'view:design' || name === 'view:split' || name === 'view:preview') setView(name.slice(5) as 'design');
  else if (name === 'data') set({ dialog: { kind: 'data' } });
}

export function setView(view: 'split' | 'design' | 'preview' | 'xml') {
  set({ view });
  if ((view === 'split' || view === 'preview') && (get().renderStale || !get().render)) requestRender(0);
}

// ---- edits: queued, so that fast edits apply in order ------------------------------------------------------------------

let queue: Promise<unknown> = Promise.resolve();

export function apply(ops: Op[], label: string, opts: { select?: boolean } = {}): Promise<string[] | null> {
  if (ops.length === 0) return Promise.resolve([]);
  const run = async () => {
    set((s) => ({ busy: s.busy + 1 }));
    try {
      const { ids, doc } = await host.apply(ops, label);
      const changed = get().doc?.model.hash !== doc.model.hash;
      adoptDoc(doc);
      if (opts.select && ids.length) set({ selection: ids, track: null });
      if (changed) requestRender();
      return ids;
    } catch (e) {
      set({ drag: null });
      fail(e);
      return null;
    } finally {
      set((s) => ({ busy: s.busy - 1 }));
    }
  };
  const p = queue.then(run);
  queue = p.catch(() => undefined);
  return p;
}

export async function undo() {
  try {
    await queue;
    await host.undo();
  } catch (e) {
    fail(e);
  }
}

export async function redo() {
  try {
    await queue;
    await host.redo();
  } catch (e) {
    fail(e);
  }
}

// ---- selection --------------------------------------------------------------------------------------------------------

export function select(ids: string[], reveal = false) {
  set({ selection: ids, track: null, editing: null });
  if (reveal && ids[0]) requestAnimationFrame(() => scrollToItem(ids[0]));
}

export function toggleSelect(id: string) {
  const l = layout();
  set((s) => {
    if (s.selection.includes(id)) return { selection: s.selection.filter((x) => x !== id), track: null };
    // A container and its own content make no sense together.
    const path = l?.nodes.get(id)?.path ?? [];
    return { selection: [...s.selection.filter((x) => !path.includes(x) && !l?.nodes.get(x)?.path.includes(id) && !['header', 'body', 'footer'].includes(x)), id], track: null, editing: null };
  });
}

export const selectTrack = (track: TrackSel) => set({ track, selection: [track.tablix], editing: null });

export function selectParent() {
  const l = layout();
  const id = get().selection[0];
  if (!l || !id) return;
  if (get().editing) return set({ editing: null });
  if (get().track) return set({ track: null });
  const n = l.nodes.get(id);
  const cell = l.cells.get(id);
  if (n) select(n.path.length ? [n.path[n.path.length - 1]] : []);
  else select(cell ? [cell.tablix] : []);
}

export function scrollToItem(id: string) {
  document.querySelector(`[data-sel="${CSS.escape(id)}"]`)?.scrollIntoView({ block: 'nearest', inline: 'nearest' });
  document.querySelector(`[data-id="${CSS.escape(id)}"]`)?.scrollIntoView({ block: 'nearest', inline: 'nearest' });
}

/** Selected items, without the ones already inside another selected item. */
export function selectedItems(): ItemModel[] {
  const l = layout();
  if (!l) return [];
  const sel = get().selection;
  return sel.filter((id) => !l.nodes.get(id)?.path.some((p) => sel.includes(p))).map((id) => l.nodes.get(id)?.item).filter((i): i is ItemModel => !!i);
}

/** Where new items go: the selected container, else the container of the selection, else the body. */
export function insertionParent(): string {
  const l = layout();
  const id = get().selection[0];
  if (!l || !id) return 'body';
  if (['header', 'body', 'footer'].includes(id)) return id;
  if (l.cells.has(id) && !l.nodes.has(id)) return id;
  const n = l.nodes.get(id);
  if (!n) return 'body';
  if (n.item.type === 'Rectangle') return n.id;
  for (let i = n.path.length - 1; i >= 0; i--) if (l.nodes.get(n.path[i])?.item.type === 'Rectangle') return n.path[i];
  return n.band;
}

// ---- item commands ------------------------------------------------------------------------------------------------------

export async function deleteSelection() {
  const { track } = get();
  if (track) return deleteTrack(track);
  const items = selectedItems();
  if (items.length === 0) return;
  const inCell = items.filter((i) => i.inCell);
  const ok = await apply([{ type: 'delete', ids: items.map((i) => i.id) }], items.length === 1 ? `Delete ${items[0].name}` : `Delete ${items.length} items`);
  if (ok && inCell.length === 0) set({ selection: [] });
}

export const duplicateSelection = () => {
  const items = selectedItems();
  if (items.length) void apply([{ type: 'duplicate', ids: items.map((i) => i.id) }], 'Duplicate', { select: true });
};

const CLIP = 'rdlc-studio:items:';

export async function copySelection(cut = false) {
  const items = selectedItems();
  if (items.length === 0) return;
  try {
    const fragments = await host.copy(items.map((i) => i.id));
    await host.writeClipboard(CLIP + JSON.stringify(fragments));
    if (cut) await deleteSelection();
    else toast(items.length === 1 ? `Copied ${items[0].name}.` : `Copied ${items.length} items.`);
  } catch (e) {
    fail(e);
  }
}

export async function paste(at?: { parent: string; x: number; y: number }) {
  let text: string;
  try {
    text = await host.readClipboard();
  } catch {
    return toast('The clipboard is not readable here. Allow clipboard access and retry.', 'error');
  }
  const parent = at?.parent ?? insertionParent();
  if (text.startsWith(CLIP)) {
    const fragments = JSON.parse(text.slice(CLIP.length)) as string[];
    await apply([{ type: 'paste', parent, fragments, x: at?.x, y: at?.y }], 'Paste', { select: true });
  } else if (text.trim()) {
    const sel = selectedItems();
    if (sel.length === 1 && sel[0].type === 'Textbox' && !at) await apply([{ type: 'text', id: sel[0].id, text: text.replace(/\r\n/g, '\n').trimEnd() }], 'Paste text');
    else await apply([{ type: 'add', itemType: 'Textbox', parent, x: at?.x ?? 10, y: at?.y ?? 10, text: text.replace(/\r\n/g, '\n').trimEnd() }], 'Paste text', { select: true });
  }
}

export function addItem(itemType: string, extra: Partial<Op> = {}) {
  const parent = extra.parent ?? insertionParent();
  const l = layout();
  let x = extra.x ?? 10;
  let y = extra.y ?? 10;
  if (extra.x === undefined && l) {
    // Below the selection when there is one, else at the top of the container.
    const sel = selectedItems().filter((i) => !i.inCell && i.parent === parent);
    if (sel.length) {
      const boxes = sel.map((i) => l.nodes.get(i.id)!.box);
      const u = union(boxes);
      const o = originOf(l, parent);
      x = u.x - o.x;
      y = u.y + u.h - o.y + 4;
    }
  }
  return apply([{ type: 'add', itemType, parent, text: itemType === 'Textbox' ? 'Text' : undefined, ...extra, x, y }], `Add ${itemType.toLowerCase()}`, { select: true });
}

let nudge: { ids: string[]; dx: number; dy: number; timer: ReturnType<typeof setTimeout> } | null = null;

/** Arrow keys: moves are shown at once and written as a single edit when the keys rest. */
export function nudgeSelection(dx: number, dy: number) {
  const l = layout();
  const items = selectedItems().filter((i) => !i.inCell);
  if (!l || items.length === 0) return;
  const ids = items.map((i) => i.id);
  if (nudge && nudge.ids.join() === ids.join()) {
    clearTimeout(nudge.timer);
    nudge.dx += dx;
    nudge.dy += dy;
  } else nudge = { ids, dx, dy, timer: 0 as unknown as ReturnType<typeof setTimeout> };
  const n = nudge;
  const boxes: Record<string, Box> = {};
  for (const i of items) {
    const b = l.nodes.get(i.id)!.box;
    const o = originOf(l, i.parent);
    boxes[i.id] = { ...b, x: Math.max(o.x, b.x + n.dx), y: Math.max(o.y, b.y + n.dy) };
  }
  set({ drag: { kind: 'move', boxes, guides: [] } });
  n.timer = setTimeout(() => {
    nudge = null;
    commitBoxes(boxes, 'Move');
  }, 350);
}

/** Writes dragged positions (sheet px) back as item geometry. */
export function commitBoxes(boxes: Record<string, Box>, label: string, parent?: string) {
  const l = layout();
  if (!l) return;
  const out: NonNullable<Op['boxes']> = [];
  for (const [id, b] of Object.entries(boxes)) {
    const n = l.nodes.get(id);
    if (!n) continue;
    const target = parent && parent !== n.item.parent ? parent : undefined;
    const o = originOf(l, target ?? n.item.parent);
    const round = (v: number) => Math.round(v * 1000) / 1000;
    const box: NonNullable<Op['boxes']>[number] = { id, x: round(b.x - o.x), y: round(b.y - o.y) };
    if (Math.abs(b.w - n.box.w) > 0.01) box.w = round(b.w);
    if (Math.abs(b.h - n.box.h) > 0.01) box.h = round(b.h);
    if (target) box.parent = target;
    out.push(box);
  }
  void apply([{ type: 'geometry', boxes: out }], label);
}

export type Align = 'left' | 'center' | 'right' | 'top' | 'middle' | 'bottom' | 'sameWidth' | 'sameHeight' | 'spaceX' | 'spaceY';

export function align(kind: Align) {
  const l = layout();
  const items = selectedItems().filter((i) => !i.inCell);
  if (!l || items.length < 2) return;
  const nodes = items.map((i) => l.nodes.get(i.id)!);
  const ref = nodes[0].box;
  const all = union(nodes.map((n) => n.box));
  const boxes: Record<string, Box> = {};
  const put = (id: string, b: Box) => (boxes[id] = b);
  if (kind === 'spaceX' || kind === 'spaceY') {
    const x = kind === 'spaceX';
    const sorted = [...nodes].sort((a, b) => (x ? a.box.x - b.box.x : a.box.y - b.box.y));
    const total = sorted.reduce((a, n) => a + (x ? n.box.w : n.box.h), 0);
    const gap = ((x ? all.w : all.h) - total) / (sorted.length - 1);
    let p = x ? all.x : all.y;
    for (const n of sorted) {
      put(n.id, x ? { ...n.box, x: p } : { ...n.box, y: p });
      p += (x ? n.box.w : n.box.h) + gap;
    }
  } else {
    for (const n of nodes) {
      const b = n.box;
      switch (kind) {
        case 'left': put(n.id, { ...b, x: ref.x }); break;
        case 'center': put(n.id, { ...b, x: ref.x + ref.w / 2 - b.w / 2 }); break;
        case 'right': put(n.id, { ...b, x: ref.x + ref.w - b.w }); break;
        case 'top': put(n.id, { ...b, y: ref.y }); break;
        case 'middle': put(n.id, { ...b, y: ref.y + ref.h / 2 - b.h / 2 }); break;
        case 'bottom': put(n.id, { ...b, y: ref.y + ref.h - b.h }); break;
        case 'sameWidth': put(n.id, { ...b, w: ref.w }); break;
        case 'sameHeight': put(n.id, { ...b, h: ref.h }); break;
      }
    }
  }
  commitBoxes(boxes, 'Align');
}

export const order = (mode: 'front' | 'back' | 'forward' | 'backward') => {
  const ids = selectedItems().filter((i) => !i.inCell).map((i) => i.id);
  if (ids.length) void apply([{ type: 'order', ids, mode }], mode === 'front' || mode === 'forward' ? 'Bring forward' : 'Send back');
};

/** Asks for a picture, embeds it and shows it: in the selected image item, or in a new one. */
export function pickImage(extra: Partial<Op> = {}, intoId?: string) {
  const input = document.createElement('input');
  input.type = 'file';
  input.accept = 'image/png,image/jpeg,image/gif,image/bmp';
  input.onchange = () => {
    const f = input.files?.[0];
    if (!f) return;
    const r = new FileReader();
    r.onload = () => {
      const url = String(r.result);
      const data = url.slice(url.indexOf(',') + 1);
      const taken = new Set(get().doc?.model.images.map((i) => i.name.toLowerCase()));
      const stem = f.name.replace(/\.\w+$/, '').replace(/[^\w]/g, '').replace(/^\d+/, '') || 'Image';
      let name = stem;
      for (let i = 2; taken.has(name.toLowerCase()); i++) name = stem + i;
      const embed: Op = { type: 'addImage', name, mimeType: f.type || 'image/png', data };
      if (intoId) {
        void apply([embed, { type: 'set', ids: [intoId], props: { Source: 'Embedded', Value: name, MIMEType: f.type || 'image/png' } }], 'Set image');
        return;
      }
      const img = new Image();
      img.onload = () => {
        // Natural size at 96 dpi, kept to something that fits a header.
        const k = Math.min(1, 240 / img.width, 160 / img.height);
        const parent = extra.parent ?? insertionParent();
        void apply([embed, { type: 'add', itemType: 'Image', parent, x: extra.x ?? 10, y: extra.y ?? 10, w: img.width * k, h: img.height * k, mimeType: f.type || 'image/png', props: { Source: 'Embedded', Value: name } }], 'Add image', { select: true });
      };
      img.onerror = () => toast('This file is not a picture.', 'error');
      img.src = url;
    };
    r.readAsDataURL(f);
  };
  input.click();
}

export const setStyle = (ids: string[], style: Record<string, string | null>, label = 'Format') => apply([{ type: 'set', ids, style }], label);
export const setProps = (ids: string[], props: Record<string, string | null>, label = 'Edit properties') => apply([{ type: 'set', ids, props }], label);

export function toggleStyle(key: string, on: string, off: string) {
  const items = selectedItems().filter((i) => i.type === 'Textbox');
  if (items.length === 0) return;
  const has = items.every((i) => i.paragraphs?.every((p) => p.runs.every((r) => (r.style[key] ?? i.style[key]) === on)));
  void setStyle(items.map((i) => i.id), { [key]: has ? off : on });
}

/** Binds a dataset field to a text box, replacing its text. */
export function bindField(id: string, field: string, dataset: string) {
  const l = layout();
  const n = l?.nodes.get(id);
  const cell = l?.cells.get(id);
  if (n?.item.type === 'Image') return void setProps([id], { Source: 'Database', Value: fieldExpr(id, field, dataset), MIMEType: 'image/png' }, 'Bind image');
  if (n && n.item.type !== 'Textbox') return;
  if (!n && cell) return void apply([{ type: 'cellItem', id, itemType: 'Textbox', text: fieldExpr(id, field, dataset) }], `Bind ${field}`, { select: true });
  void apply([{ type: 'text', id, text: fieldExpr(id, field, dataset) }], `Bind ${field}`);
}

/** Outside a table a field needs an aggregate with its dataset. */
export function fieldExpr(near: string, field: string, dataset: string): string {
  const l = layout();
  const n = l?.nodes.get(near);
  const inTable = l?.cells.has(near) || n?.cell || n?.path.some((p) => l?.nodes.get(p)?.item.type === 'Tablix') || n?.item.type === 'Tablix';
  return inTable ? `=Fields!${field}.Value` : `=First(Fields!${field}.Value, "${dataset}")`;
}

// ---- table commands --------------------------------------------------------------------------------------------------------

/** Row/column the selection stands for: an explicit track, or the cell holding the selected item. */
export function currentCell(): { tablix: string; row: number; col: number; colSpan: number } | null {
  const l = layout();
  const { selection, track } = get();
  if (!l) return null;
  if (track) return { tablix: track.tablix, row: track.axis === 'row' ? track.index : 0, col: track.axis === 'col' ? track.index : 0, colSpan: track.axis === 'col' ? track.count : 1 };
  const id = selection[0];
  if (!id) return null;
  const c = l.cells.get(id);
  if (c) return c;
  // The innermost cell decides: a header cell of a nested table is not a cell of the table around it.
  let n = l.nodes.get(id);
  while (n) {
    if (n.cell) return n.cell.area === 'body' ? n.cell : null;
    n = n.path.length ? l.nodes.get(n.path[n.path.length - 1]) : undefined;
  }
  return null;
}

export interface TableSpot { tablix: string; row: number; rowSpan: number; col: number; colSpan: number; area: 'body' | 'row' | 'column' }

/** The body rows and columns the selection stands for, header cells included. -1 where it has none (a row header has no column). */
export function tableSpot(): TableSpot | null {
  const body = currentCell();
  if (body) return { ...body, rowSpan: 1, area: 'body' };
  const l = layout();
  const id = get().selection[0];
  let n = id ? l?.nodes.get(id) : undefined;
  while (n && !n.cell) n = n.path.length ? l!.nodes.get(n.path[n.path.length - 1]) : undefined;
  const c = n?.cell;
  if (c?.area === 'row' && c.row >= 0) return { tablix: c.tablix, row: c.row, rowSpan: c.rowSpan ?? 1, col: -1, colSpan: 1, area: 'row' };
  if (c?.area === 'column' && c.col >= 0) return { tablix: c.tablix, row: -1, rowSpan: 1, col: c.col, colSpan: c.colSpan, area: 'column' };
  return null;
}

export function insertColumn(where: 'before' | 'after') {
  const c = tableSpot();
  if (!c || c.col < 0) return;
  const col = where === 'after' ? c.col + c.colSpan - 1 : c.col;
  void apply([{ type: 'insertColumn', id: c.tablix, col, mode: where }], 'Insert column').then((ok) => ok && selectTrack({ tablix: c.tablix, axis: 'col', index: where === 'after' ? col + 1 : col, count: 1 }));
}

export function insertRow(where: 'above' | 'below' | 'outsideAbove' | 'outsideBelow') {
  const c = tableSpot();
  if (!c || c.row < 0) return;
  const below = where === 'below' || where === 'outsideBelow';
  const row = below ? c.row + c.rowSpan - 1 : c.row;
  void apply([{ type: 'insertRow', id: c.tablix, row, mode: where }], 'Insert row').then((ok) => ok && selectTrack({ tablix: c.tablix, axis: 'row', index: below ? row + 1 : row, count: 1 }));
}

export async function deleteTrack(t: TrackSel) {
  const ok = await apply([t.axis === 'col' ? { type: 'deleteColumn', id: t.tablix, col: t.index, count: t.count } : { type: 'deleteRow', id: t.tablix, row: t.index, count: t.count }], t.axis === 'col' ? 'Delete column' : 'Delete row');
  if (ok) set({ track: null, selection: [t.tablix] });
}

export function mergeRight() {
  const l = layout();
  const sel = get().selection;
  const cells = sel.map((id) => l?.cells.get(id) ?? (l?.nodes.get(id)?.cell?.area === 'body' ? l.nodes.get(id)!.cell! : null)).filter((c): c is NonNullable<typeof c> => !!c);
  const first = cells[0] ?? currentCell();
  if (!first) return;
  const sameRow = cells.filter((c) => c.row === first.row && c.tablix === first.tablix);
  const from = Math.min(first.col, ...sameRow.map((c) => c.col));
  const to = sameRow.length > 1 ? Math.max(...sameRow.map((c) => c.col + c.colSpan)) : first.col + first.colSpan + 1;
  void apply([{ type: 'mergeCells', id: first.tablix, row: first.row, col: from, count: to - from }], 'Merge cells');
}

export function splitCell() {
  const c = currentCell();
  if (c) void apply([{ type: 'splitCell', id: c.tablix, row: c.row, col: c.col }], 'Split cell');
}

// ---- AI context --------------------------------------------------------------------------------------------------------------

export async function aiContext(): Promise<string> {
  const { doc, render } = get();
  const items = selectedItems();
  const lines = [`Layout: ${doc!.info.path}${doc!.info.alPath ? `\nAL object: ${doc!.info.alPath}` : ''}`];
  for (const i of items.slice(0, 6)) {
    const s = await host.snippet(i.id);
    lines.push(`\n${i.type} "${i.name}", lines ${s.startLine}-${s.endLine}:`, '```xml', s.xml.length > 6000 ? s.xml.slice(0, 6000) + '\n…' : s.xml, '```');
  }
  const problems = [...(render?.errors ?? []), ...(render?.warnings ?? [])].slice(0, 8);
  if (problems.length) lines.push('\nEngine messages:', ...problems.map((p) => `- ${p.itemId ? p.itemId + ': ' : ''}${p.message}`));
  return lines.join('\n');
}

export async function sendToAi() {
  try {
    const text = await aiContext();
    if (host.sendToAi) toast(await host.sendToAi(text, get().selection[0] ?? null), 'ok');
    else {
      await host.writeClipboard(text);
      toast('Context copied: paste it in your AI assistant.', 'ok');
    }
  } catch (e) {
    fail(e);
  }
}

// ---- data ---------------------------------------------------------------------------------------------------------------------

export function adoptData(data: DataState) {
  set({ data });
  requestRender(50);
}

export async function saveSettings(s: Partial<Settings>) {
  try {
    set({ settings: await host.setSettings(s) });
    requestRender(50);
  } catch (e) {
    fail(e);
  }
}

export function editText(id: string) {
  const i = itemOf(id);
  if (i?.type === 'Textbox') set({ editing: id, selection: [id], track: null });
}

export function openExpression(title: string, value: string, onSave: (v: string) => void, itemId?: string) {
  set({ dialog: { kind: 'expr', title, value, onSave, itemId } });
}

export function editExpression(id: string) {
  const i = itemOf(id);
  if (!i) return;
  if (i.type === 'Textbox') openExpression(i.name, textOf(i), (v) => void apply([{ type: 'text', id, text: v }], 'Edit text'), id);
  else if (i.type === 'Image') openExpression(i.name, i.value ?? '', (v) => void setProps([id], { Value: v }), id);
}

export { gridPx };
