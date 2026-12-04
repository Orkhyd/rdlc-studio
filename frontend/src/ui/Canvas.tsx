import { useEffect, useLayoutEffect, useMemo, useRef, useState } from 'react';
import type { CSSProperties, DragEvent, MouseEvent, PointerEvent } from 'react';
import type { BandId, ReportModel } from '../host';
import { apply, commitBoxes, bindField, currentCell, editText, fieldExpr, gridPx, layout as currentLayout, select, selectTrack, toggleSelect } from '../state/actions';
import { containerAt, intersects, isSimpleText, textOf, union } from '../state/layout';
import type { Box, Layout, Node } from '../state/layout';
import { get, set, toast, useStore } from '../state/store';
import type { Drag } from '../state/store';
import { Placed } from './ItemView';
import type { Paint } from './ItemView';
import { screenRect } from './geometry';
import { Overlay } from './Overlay';
import { useTheValues } from './valuesContext';

export const FIELD_MIME = 'application/x-rdlc-field';

export function Canvas() {
  const v = useTheValues();
  const zoom = useStore((s) => s.zoom);
  const showValues = useStore((s) => s.values);
  const outlines = useStore((s) => s.outlines);
  const editing = useStore((s) => s.editing);
  const drag = useStore((s) => s.drag);
  const scroller = useRef<HTMLDivElement>(null);
  const sheet = useRef<HTMLDivElement>(null);
  const [marquee, setMarquee] = useState<Box | null>(null);
  const [bandDrag, setBandDrag] = useState<{ id: BandId; h: number } | null>(null);

  const paint: Paint | null = useMemo(() => v && { ...v, showValues }, [v, showValues]);

  // A newly opened report is fitted to the pane when it does not fit by itself.
  const path = useStore((s) => s.doc?.info.path);
  const fitted = useRef<string | null>(null);
  useEffect(() => {
    if (!path || fitted.current === path || !scroller.current) return;
    fitted.current = path;
    const l = currentLayout();
    const room = scroller.current.clientWidth - 70;
    if (l && room > 100 && (l.width * get().zoom > room || get().zoom < 0.5)) set({ zoom: clampZoom(Math.min(1.25, room / l.width)) });
  }, [path]);

  // Ctrl+wheel zooms around the pointer.
  const anchor = useRef<{ x: number; y: number; px: number; py: number } | null>(null);
  useEffect(() => {
    const el = scroller.current;
    if (!el) return;
    const onWheel = (e: WheelEvent) => {
      if (!e.ctrlKey && !e.metaKey) return;
      e.preventDefault();
      const z = get().zoom;
      const r = screenRect(sheet.current!, z);
      anchor.current = { x: (e.clientX - r.left) / z, y: (e.clientY - r.top) / z, px: e.clientX, py: e.clientY };
      set({ zoom: clampZoom(z * Math.exp(-e.deltaY * 0.0015)) });
    };
    el.addEventListener('wheel', onWheel, { passive: false });
    return () => el.removeEventListener('wheel', onWheel);
  }, []);
  useLayoutEffect(() => {
    const a = anchor.current;
    if (!a || !sheet.current || !scroller.current) return;
    anchor.current = null;
    const r = screenRect(sheet.current, zoom);
    scroller.current.scrollLeft += r.left + a.x * zoom - a.px;
    scroller.current.scrollTop += r.top + a.y * zoom - a.py;
  }, [zoom]);

  if (!v || !paint) return null;
  const { model, layout } = v;

  const point = (e: { clientX: number; clientY: number }) => {
    const r = screenRect(sheet.current!, zoom);
    return { x: (e.clientX - r.left) / zoom, y: (e.clientY - r.top) / zoom };
  };

  const onPointerDown = (e: PointerEvent) => {
    if (e.button === 1) return pan(e, scroller.current!);
    if (e.button !== 0) return;
    const t = e.target as HTMLElement;
    if (t.closest('.inline-edit')) return;
    if (get().menu) set({ menu: null });
    if (get().editing) (document.activeElement as HTMLElement | null)?.blur();
    scroller.current?.focus({ preventScroll: true });
    const data = (name: string) => t.closest<HTMLElement>(`[data-${name}]`)?.getAttribute('data-' + name) ?? null;

    const handle = data('handle');
    if (handle) return resize(e, layout, model, handle, zoom);
    const divider = data('divider');
    if (divider) return resizeTrack(e, layout, divider, zoom);
    const bandHandle = data('band-handle') as BandId | null;
    if (bandHandle) return resizeBand(e, layout, bandHandle, zoom, setBandDrag);
    const trackAttr = data('track');
    if (trackAttr) {
      const [tablix, axis, i] = trackAttr.split('|');
      const cur = get().track;
      const index = Number(i);
      if (e.shiftKey && cur?.tablix === tablix && cur.axis === axis) {
        const first = Math.min(cur.index, index);
        selectTrack({ ...cur, index: first, count: Math.max(cur.index + cur.count - 1, index) - first + 1 });
      } else selectTrack({ tablix, axis: axis as 'row' | 'col', index, count: 1 });
      return;
    }
    const grip = data('grip');
    if (grip) {
      if (!get().selection.includes(grip) || get().track) select([grip]);
      return move(e, layout, model, zoom, point);
    }

    const id = data('id') ?? data('cell');
    if (!id) {
      const band = data('band');
      if (!e.shiftKey && !e.ctrlKey) select(band && t.classList.contains('band-tab') ? [band] : []);
      if (t.classList.contains('band-tab')) return;
      return marqueeSelect(e, layout, point, setMarquee);
    }
    if (e.ctrlKey || e.metaKey || e.shiftKey) {
      // Ctrl+drag copies, so a ctrl-click only toggles on release without movement.
      if (get().selection.includes(id) && (e.ctrlKey || e.metaKey)) return move(e, layout, model, zoom, point, () => toggleSelect(id));
      return toggleSelect(id);
    }
    if (!get().selection.includes(id) || get().track) select([id]);
    const n = layout.nodes.get(id);
    if (!n || n.item.inCell) return cellRange(e, layout, id, point, get().selection.length > 1);
    move(e, layout, model, zoom, point, () => get().selection.length > 1 && select([id]));
  };

  const onDoubleClick = (e: MouseEvent) => {
    const t = under(e);
    const id = t.closest('[data-id]')?.getAttribute('data-id');
    const cell = t.closest('[data-cell]')?.getAttribute('data-cell');
    if (cell && !id?.startsWith(cell)) {
      void apply([{ type: 'cellItem', id: cell, itemType: 'Textbox' }], 'Add text box', { select: true }).then((ids) => ids?.[0] && editText(ids[0]));
      return;
    }
    const n = id ? layout.nodes.get(id) : undefined;
    if (n?.item.type !== 'Textbox') return;
    if (isSimpleText(n.item)) editText(n.id);
    else {
      set({ showRight: true });
      toast('This text box mixes formats: edit each part in the properties panel.');
    }
  };

  const onHover = (e: PointerEvent) => {
    if (e.buttons || get().drag) return;
    const id = (e.target as HTMLElement).closest('[data-id]')?.getAttribute('data-id') ?? null;
    if (id !== get().hover) set({ hover: id });
  };

  // Fields dragged from the panel.
  const onDragOver = (e: DragEvent) => {
    if (!e.dataTransfer.types.includes(FIELD_MIME)) return;
    e.preventDefault();
    e.dataTransfer.dropEffect = 'copy';
    const el = under(e);
    const id = el.closest('[data-id]')?.getAttribute('data-id') ?? el.closest('[data-cell]')?.getAttribute('data-cell') ?? null;
    if (id !== get().hover) set({ hover: id });
  };
  const onDrop = (e: DragEvent) => {
    const raw = e.dataTransfer.getData(FIELD_MIME);
    if (!raw) return;
    e.preventDefault();
    const f = JSON.parse(raw) as { expr?: string; field?: string; dataset?: string; name: string; image?: boolean };
    // Dividers cover the text of tight rows: drop on what is under them.
    const el = under(e);
    const id = el.closest('[data-id]')?.getAttribute('data-id') ?? null;
    const cell = el.closest('[data-cell]')?.getAttribute('data-cell') ?? null;
    const n = id ? layout.nodes.get(id) : undefined;
    const onto = n && (n.item.type === 'Textbox' || n.item.type === 'Image') ? n.id : cell;
    set({ hover: null });
    if (onto && (n?.item.inCell || cell || e.altKey || n?.item.type === 'Image' || (n && textOf(n.item) === ''))) {
      if (f.field) bindField(onto, f.field, f.dataset ?? '');
      else if (f.expr) void apply([{ type: 'text', id: onto, text: f.expr }], 'Set text');
      select([onto]);
      return;
    }
    const p = point(e);
    const c = containerAt(layout, p.x, p.y, new Set());
    if (!c) return;
    const g = gridPx(model.unit);
    const x = Math.max(0, Math.round((p.x - c.x) / g) * g);
    const y = Math.max(0, Math.round((p.y - c.y) / g) * g);
    const expr = f.field ? fieldExpr(c.id, f.field, f.dataset ?? '') : f.expr!;
    if (f.image) void apply([{ type: 'add', itemType: 'Image', parent: c.id, x, y, name: f.name, props: { Source: f.field ? 'Database' : 'Embedded', Value: f.field ? expr : f.name } }], 'Add image', { select: true });
    else void apply([{ type: 'add', itemType: 'Textbox', parent: c.id, x, y, text: expr, name: f.name }], `Add ${f.name}`, { select: true });
  };

  const onContextMenu = (e: MouseEvent) => {
    e.preventDefault();
    const t = under(e);
    const tr = t.closest('[data-track]')?.getAttribute('data-track');
    const id = t.closest('[data-id]')?.getAttribute('data-id') ?? t.closest('[data-cell]')?.getAttribute('data-cell') ?? t.closest('[data-grip]')?.getAttribute('data-grip') ?? null;
    if (tr) {
      const [tablix, axis, i] = tr.split('|');
      const cur = get().track;
      if (!(cur && cur.tablix === tablix && cur.axis === axis && Number(i) >= cur.index && Number(i) < cur.index + cur.count)) selectTrack({ tablix, axis: axis as 'row' | 'col', index: Number(i), count: 1 });
    } else if (id && !get().selection.includes(id)) select([id]);
    else if (!id) select([]);
    set({ menu: { x: e.clientX, y: e.clientY, target: id } });
  };

  const pageRight = model.page.width.px - model.page.left.px - model.page.right.px;

  return (
    <div className="canvas" ref={scroller} tabIndex={0} data-canvas onPointerDown={onPointerDown} onDoubleClick={onDoubleClick} onPointerMove={onHover} onPointerLeave={() => get().hover && set({ hover: null })} onDragOver={onDragOver} onDrop={onDrop} onDragLeave={() => get().hover && set({ hover: null })} onContextMenu={onContextMenu}>
      <div className="canvas-pad" style={{ width: layout.width * zoom + 120, height: layout.height * zoom + 160 }}>
        <Ruler unit={model.unit} zoom={zoom} length={layout.width} />
        <div className={`sheet${outlines ? ' outlines' : ''}${drag ? ' dragging' : ''}${showValues ? '' : ' exprs'}`} ref={sheet} style={{ width: layout.width, height: layout.height, zoom } as CSSProperties}>
          {layout.bands.map((b) => {
            const h = bandDrag?.id === b.id ? bandDrag.h : b.box.h;
            const bm = model.bands.find((x) => x.id === b.id)!;
            const bg = bm.style.BackgroundColor;
            return (
              <div key={b.id} className="band" data-band={b.id} style={{ top: b.box.y, width: layout.width, height: h }}>
                <div className="band-tab" data-band={b.id}>{b.label}</div>
                <div className="paper" style={{ width: b.box.w, height: h, backgroundColor: bg && !bg.startsWith('=') ? bg : undefined }} />
                {pageRight > 0 && pageRight < layout.width && <div className="page-edge" style={{ left: pageRight, height: h }} title="Right edge of the printable area" />}
                <div className="band-handle" data-band-handle={b.id} title={`Drag to change the height of the ${b.label.toLowerCase()}`} style={{ top: h - 3 / zoom, height: 6 / zoom }} />
              </div>
            );
          })}
          <Items paint={paint} drag={drag} />
          <Overlay model={model} layout={layout} zoom={zoom} />
          {marquee && <div className="marquee" style={{ left: marquee.x, top: marquee.y, width: marquee.w, height: marquee.h, borderWidth: 1 / zoom }} />}
          {editing && layout.nodes.get(editing) && <InlineEdit node={layout.nodes.get(editing)!} zoom={zoom} />}
        </div>
      </div>
    </div>
  );
}

/** What lies under the pointer, looking through the table dividers: in tight rows they cover the text. */
function under(e: { clientX: number; clientY: number; target: EventTarget | null }): HTMLElement {
  const t = e.target as HTMLElement;
  if (!t.closest('[data-divider]')) return t;
  return (document.elementsFromPoint(e.clientX, e.clientY).find((x) => !x.closest('[data-divider]') && x.closest('[data-id], [data-cell], [data-track]')) as HTMLElement | undefined) ?? t;
}

export const clampZoom = (z: number) => Math.min(4, Math.max(0.2, Math.round(z * 100) / 100));

function Items({ paint, drag }: { paint: Paint; drag: Drag | null }) {
  return (
    <>
      {paint.model.bands.map((b) => {
        const band = paint.layout.bands.find((x) => x.id === b.id)!;
        return (
          <div key={b.id} className="band-items" style={{ top: band.box.y }}>
            {b.items.map((i) => (
              <Placed key={i.id} node={paint.layout.nodes.get(i.id)!} paint={paint} origin={band.box} drag={drag} />
            ))}
          </div>
        );
      })}
    </>
  );
}

function Ruler({ unit, zoom, length }: { unit: string; zoom: number; length: number }) {
  const per = unit === 'in' ? 96 : unit === 'mm' ? (96 / 25.4) * 10 : 96 / 2.54;
  const n = Math.ceil(length / per);
  const step = per * zoom < 18 ? 5 : 1;
  return (
    <div className="ruler" style={{ width: length * zoom }}>
      {Array.from({ length: n + 1 }, (_, i) => (i % step === 0 ? <span key={i} style={{ left: i * per * zoom }}>{unit === 'mm' ? i * 10 : i}</span> : null))}
    </div>
  );
}

// ---- gestures -------------------------------------------------------------------------------------------------

function gesture(e: PointerEvent, onMove: (m: globalThis.PointerEvent) => void, onUp: (m: globalThis.PointerEvent, cancelled: boolean) => void) {
  const move = (m: globalThis.PointerEvent) => onMove(m);
  const end = (cancelled: boolean) => (m: globalThis.PointerEvent | KeyboardEvent) => {
    if (m instanceof KeyboardEvent && m.key !== 'Escape') return;
    if (m instanceof KeyboardEvent) m.stopPropagation();
    window.removeEventListener('pointermove', move);
    window.removeEventListener('pointerup', up);
    window.removeEventListener('pointercancel', cancel);
    window.removeEventListener('keydown', cancel, true);
    document.body.classList.remove('gesturing');
    onUp(m as globalThis.PointerEvent, cancelled);
  };
  const up = end(false);
  const cancel = end(true);
  document.body.classList.add('gesturing');
  window.addEventListener('pointermove', move);
  window.addEventListener('pointerup', up);
  window.addEventListener('pointercancel', cancel);
  window.addEventListener('keydown', cancel, true);
  e.preventDefault();
}

function pan(e: PointerEvent, el: HTMLElement) {
  const sx = el.scrollLeft + e.clientX;
  const sy = el.scrollTop + e.clientY;
  gesture(e, (m) => {
    el.scrollLeft = sx - m.clientX;
    el.scrollTop = sy - m.clientY;
  }, () => undefined);
}

interface Snap { dx: number; dy: number; guides: Drag['guides'] }

/** Aligns a moving box with the edges and centres of its neighbours, else with the grid. */
function snapBox(layout: Layout, box: Box, ignore: Set<string>, parent: string, grid: number, tolerance: number, axes: { x: boolean; y: boolean }, edges: { x: ('l' | 'c' | 'r')[]; y: ('t' | 'm' | 'b')[] }): Snap {
  const near = layout.list.filter((n) => n.item.parent === parent && !ignore.has(n.id)).map((n) => n.box);
  const container = layout.nodes.get(parent)?.box ?? layout.bands.find((b) => b.id === parent)?.box;
  if (container) near.push(container);
  let bestX: { d: number; at: number } | null = null;
  let bestY: { d: number; at: number } | null = null;
  const mine = { x: { l: box.x, c: box.x + box.w / 2, r: box.x + box.w }, y: { t: box.y, m: box.y + box.h / 2, b: box.y + box.h } };
  for (const o of near) {
    if (axes.x) for (const at of [o.x, o.x + o.w / 2, o.x + o.w]) for (const k of edges.x) {
      const d = at - mine.x[k];
      if (Math.abs(d) <= tolerance && (!bestX || Math.abs(d) < Math.abs(bestX.d))) bestX = { d, at };
    }
    if (axes.y) for (const at of [o.y, o.y + o.h / 2, o.y + o.h]) for (const k of edges.y) {
      const d = at - mine.y[k];
      if (Math.abs(d) <= tolerance && (!bestY || Math.abs(d) < Math.abs(bestY.d))) bestY = { d, at };
    }
  }
  const guides: Drag['guides'] = [];
  const ox = container?.x ?? 0;
  const oy = container?.y ?? 0;
  const gridSnap = (v: number, o: number) => Math.round((v - o) / grid) * grid + o - v;
  const dx = bestX ? bestX.d : axes.x ? gridSnap(edges.x.includes('l') ? box.x : box.x + box.w, ox) : 0;
  const dy = bestY ? bestY.d : axes.y ? gridSnap(edges.y.includes('t') ? box.y : box.y + box.h, oy) : 0;
  const moved = { ...box, x: box.x + dx, y: box.y + dy };
  if (bestX) {
    const hits = near.filter((o) => [o.x, o.x + o.w / 2, o.x + o.w].some((v) => Math.abs(v - bestX!.at) < 0.1));
    const u = union([...hits, moved]);
    guides.push({ axis: 'x', at: bestX.at, from: u.y, to: u.y + u.h });
  }
  if (bestY) {
    const hits = near.filter((o) => [o.y, o.y + o.h / 2, o.y + o.h].some((v) => Math.abs(v - bestY!.at) < 0.1));
    const u = union([...hits, moved]);
    guides.push({ axis: 'y', at: bestY.at, from: u.x, to: u.x + u.w });
  }
  return { dx, dy, guides };
}

function move(e: PointerEvent, layout: Layout, model: ReportModel, zoom: number, point: (m: { clientX: number; clientY: number }) => { x: number; y: number }, onClick?: () => void) {
  const sel = get().selection;
  const nodes = sel.filter((id) => !layout.nodes.get(id)?.path.some((p) => sel.includes(p))).map((id) => layout.nodes.get(id)).filter((n): n is Node => !!n && !n.item.inCell);
  if (nodes.length === 0) return;
  const ids = new Set(nodes.map((n) => n.id));
  const start = point(e);
  const from = union(nodes.map((n) => n.box));
  const parent = nodes[0].item.parent;
  const sameParent = nodes.every((n) => n.item.parent === parent);
  let dx = 0;
  let dy = 0;
  let moved = false;
  let target: string | undefined;

  gesture(e, (m) => {
    const p = point(m);
    let ddx = p.x - start.x;
    let ddy = p.y - start.y;
    if (!moved && Math.hypot(ddx, ddy) * zoom < 4) return;
    moved = true;
    if (m.shiftKey) {
      if (Math.abs(ddx) > Math.abs(ddy)) ddy = 0;
      else ddx = 0;
    }
    const c = containerAt(layout, p.x, p.y, ids);
    target = c && sameParent && c.id !== parent ? c.id : undefined;
    const raw = { ...from, x: from.x + ddx, y: from.y + ddy };
    const s = get().snap && !m.altKey ? snapBox(layout, raw, ids, target ?? parent, gridPx(model.unit), 5 / zoom, { x: ddx !== 0, y: ddy !== 0 }, { x: ['l', 'c', 'r'], y: ['t', 'm', 'b'] }) : { dx: 0, dy: 0, guides: [] };
    dx = ddx + s.dx;
    dy = ddy + s.dy;
    const origin = layout.nodes.get(target ?? parent)?.box ?? layout.bands.find((b) => b.id === (target ?? parent))?.box ?? { x: 0, y: 0 };
    dx = Math.max(dx, origin.x - from.x);
    dy = Math.max(dy, origin.y - from.y);
    set({ hover: null, drag: { kind: 'move', parent: target, guides: s.guides, boxes: Object.fromEntries(nodes.map((n) => [n.id, { ...n.box, x: n.box.x + dx, y: n.box.y + dy }])) } });
  }, (m, cancelled) => {
    if (!moved || cancelled) {
      set({ drag: null });
      if (!moved && !cancelled) onClick?.();
      return;
    }
    const boxes = get().drag!.boxes;
    if (m.ctrlKey || m.metaKey) {
      set({ drag: null });
      void apply([{ type: 'duplicate', ids: [...ids], x: dx, y: dy }], 'Duplicate', { select: true });
    } else if (Math.abs(dx) < 0.01 && Math.abs(dy) < 0.01 && !target) set({ drag: null });
    else commitBoxes(boxes, nodes.length === 1 ? `Move ${nodes[0].item.name}` : 'Move items', target);
  });
}

function resize(e: PointerEvent, layout: Layout, model: ReportModel, dir: string, zoom: number) {
  const n = layout.nodes.get(get().selection[0]);
  if (!n) return;
  const sx = e.clientX;
  const sy = e.clientY;
  const b = n.box;
  const line = n.item.type === 'Line';
  const min = line ? 0 : 4;
  let box = b;
  gesture(e, (m) => {
    const dx = (m.clientX - sx) / zoom;
    const dy = (m.clientY - sy) / zoom;
    let l = b.x;
    let t = b.y;
    let r = b.x + b.w;
    let bt = b.y + b.h;
    if (dir.includes('w')) l += dx;
    if (dir.includes('e')) r += dx;
    if (dir.includes('n')) t += dy;
    if (dir.includes('s')) bt += dy;
    if (line && m.shiftKey) {
      // Straight lines.
      if (Math.abs(r - l) > Math.abs(bt - t)) {
        if (dir.includes('n')) t = bt;
        else bt = t;
      } else if (dir.includes('w')) l = r;
      else r = l;
    }
    let guides: Drag['guides'] = [];
    if (get().snap && !m.altKey) {
      const moving = { x: dir.includes('w') ? l : r, y: dir.includes('n') ? t : bt, w: 0, h: 0 };
      const s = snapBox(layout, moving, new Set([n.id]), n.item.parent, gridPx(model.unit), 5 / zoom, { x: /[ew]/.test(dir), y: /[ns]/.test(dir) }, { x: ['l'], y: ['t'] });
      guides = s.guides;
      if (dir.includes('w')) l += s.dx;
      if (dir.includes('e')) r += s.dx;
      if (dir.includes('n')) t += s.dy;
      if (dir.includes('s')) bt += s.dy;
    }
    const o = layout.nodes.get(n.item.parent)?.box ?? layout.bands.find((x) => x.id === n.item.parent)?.box ?? { x: 0, y: 0 };
    l = Math.max(o.x, Math.min(l, r - min));
    t = Math.max(o.y, Math.min(t, bt - min));
    r = Math.max(r, l + min);
    bt = Math.max(bt, t + min);
    box = { x: l, y: t, w: r - l, h: bt - t };
    set({ drag: { kind: 'resize', guides, boxes: { [n.id]: box } } });
  }, (_, cancelled) => {
    if (cancelled || box === b) return set({ drag: null });
    commitBoxes({ [n.id]: box }, `Resize ${n.item.name}`);
  });
}

function resizeTrack(e: PointerEvent, layout: Layout, spec: string, zoom: number) {
  const [id, axis, idx] = spec.split('|');
  const i = Number(idx);
  const n = layout.nodes.get(id);
  const t = n?.item.tablix;
  if (!n || !t) return;
  const col = axis === 'col';
  const size = col ? t.columns[i].px : t.rows[i].height.px;
  const start = col ? e.clientX : e.clientY;
  const el = e.currentTarget.querySelector<HTMLElement>(`[data-divider="${CSS.escape(spec)}"]`);
  let next = size;
  let keep = false;
  const g = gridPx(get().doc!.model.unit) / 2;
  gesture(e, (m) => {
    const d = ((col ? m.clientX : m.clientY) - start) / zoom;
    next = Math.max(col ? 4 : 2, size + d);
    if (get().snap && !m.altKey) next = Math.max(g, Math.round(next / g) * g);
    keep = m.shiftKey;
    if (el) {
      el.classList.add('active');
      el.style.transform = col ? `translateX(${next - size}px)` : `translateY(${next - size}px)`;
    }
  }, (m, cancelled) => {
    if (el) {
      el.classList.remove('active');
      el.style.transform = '';
    }
    if (cancelled || Math.abs(next - size) < 0.2) {
      if (cancelled) return;
      // A click that did not drag was meant for what the divider covers.
      const t = under(m);
      const hit = t.closest('[data-id]')?.getAttribute('data-id') ?? t.closest('[data-cell]')?.getAttribute('data-cell');
      const bar = t.closest('[data-track]')?.getAttribute('data-track')?.split('|');
      if (bar) selectTrack({ tablix: bar[0], axis: bar[1] as 'row' | 'col', index: Number(bar[2]), count: 1 });
      else if (hit && (m.ctrlKey || m.shiftKey)) toggleSelect(hit);
      else if (hit) select([hit]);
      return;
    }
    void apply([col ? { type: 'track', id, col: i, w: next, mode: keep ? 'keepTotal' : undefined } : { type: 'track', id, row: i, h: next }], col ? 'Resize column' : 'Resize row');
  });
}

function resizeBand(e: PointerEvent, layout: Layout, id: BandId, zoom: number, show: (b: { id: BandId; h: number } | null) => void) {
  const b = layout.bands.find((x) => x.id === id)!;
  const start = e.clientY;
  let h = b.box.h;
  const g = gridPx(get().doc!.model.unit);
  gesture(e, (m) => {
    h = Math.max(4, Math.round((b.box.h + (m.clientY - start) / zoom) / g) * g);
    show({ id, h });
  }, (_, cancelled) => {
    show(null);
    if (cancelled || Math.abs(h - b.box.h) < 0.2) return cancelled ? undefined : select([id]);
    void apply([{ type: 'band', id, h }], `Resize ${b.label.toLowerCase()}`);
  });
}

function marqueeSelect(e: PointerEvent, layout: Layout, point: (m: { clientX: number; clientY: number }) => { x: number; y: number }, show: (b: Box | null) => void) {
  const s = point(e);
  const before = e.shiftKey || e.ctrlKey ? get().selection : [];
  let box: Box | null = null;
  gesture(e, (m) => {
    const p = point(m);
    box = { x: Math.min(s.x, p.x), y: Math.min(s.y, p.y), w: Math.abs(p.x - s.x), h: Math.abs(p.y - s.y) };
    if (box.w < 3 && box.h < 3) return;
    show(box);
    // Top level of the container the marquee started in.
    const inside = containerAt(layout, s.x, s.y, new Set())?.id;
    const hit = layout.list.filter((n) => n.item.parent === inside && !n.item.inCell && intersects(n.box, box!)).map((n) => n.id);
    set({ selection: [...new Set([...before, ...hit])], track: null });
  }, () => show(null));
}

/** Dragging across cells selects the block between them. */
function cellRange(e: PointerEvent, layout: Layout, id: string, point: (m: { clientX: number; clientY: number }) => { x: number; y: number }, multi: boolean) {
  const cellOf = (x: number, y: number, tablix?: string) => {
    let best: { tablix: string; row: number; col: number } | null = null;
    for (const c of layout.cells.values())
      if ((!tablix || c.tablix === tablix) && x >= c.box.x && x < c.box.x + c.box.w && y >= c.box.y && y < c.box.y + c.box.h) best = c;
    return best;
  };
  const first = currentCell();
  if (!first) return;
  let moved = false;
  const s = point(e);
  gesture(e, (m) => {
    const p = point(m);
    if (!moved && Math.hypot(p.x - s.x, p.y - s.y) < 6) return;
    const c = cellOf(p.x, p.y, first.tablix);
    if (!c || (!moved && c.row === first.row && c.col === first.col)) return;
    moved = true;
    const r0 = Math.min(first.row, c.row);
    const r1 = Math.max(first.row, c.row);
    const c0 = Math.min(first.col, c.col);
    const c1 = Math.max(first.col, c.col);
    const ids: string[] = [];
    for (const k of layout.cells.values()) {
      if (k.tablix !== first.tablix || k.row < r0 || k.row > r1 || k.col < c0 || k.col > c1) continue;
      const inner = layout.list.find((n) => n.cell?.tablix === k.tablix && n.cell.row === k.row && n.cell.col === k.col);
      ids.push(inner?.id ?? k.id);
    }
    set({ selection: ids, track: null });
  }, () => {
    if (!moved && multi) select([id]);
  });
}

// ---- inline editing ------------------------------------------------------------------------------------------------

function InlineEdit({ node, zoom }: { node: Node; zoom: number }) {
  const initial = textOf(node.item);
  const [text, setText] = useState(initial);
  const ref = useRef<HTMLTextAreaElement>(null);
  const done = useRef(false);
  useEffect(() => {
    ref.current?.focus({ preventScroll: true });
    ref.current?.select();
  }, []);
  useLayoutEffect(() => {
    const el = ref.current;
    if (!el) return;
    el.style.height = '0px';
    el.style.height = Math.max(node.box.h, el.scrollHeight + 2) + 'px';
  }, [text, node.box.h]);
  const finish = (save: boolean) => {
    if (done.current) return;
    done.current = true;
    set({ editing: null });
    if (save && text !== initial) void apply([{ type: 'text', id: node.id, text }], `Edit ${node.item.name}`);
    document.querySelector<HTMLElement>('[data-canvas]')?.focus({ preventScroll: true });
  };
  const isExpr = text.trimStart().startsWith('=');
  return (
    <div className="inline-edit" style={{ left: node.box.x, top: node.box.y, minWidth: Math.max(node.box.w, (isExpr ? 260 : 60) / zoom) }}>
      <textarea
        ref={ref}
        value={text}
        spellCheck={false}
        className={isExpr ? 'mono' : undefined}
        style={{ fontSize: isExpr ? 12 / zoom : Math.max(11 / zoom, 12) }}
        onChange={(e) => setText(e.target.value)}
        onBlur={() => finish(true)}
        onKeyDown={(e) => {
          e.stopPropagation();
          if (e.key === 'Enter' && !e.shiftKey && !e.altKey) {
            e.preventDefault();
            finish(true);
          } else if (e.key === 'Escape') finish(false);
          else if (e.key === 'Tab') {
            e.preventDefault();
            finish(true);
            const l = currentLayout();
            const c = node.cell;
            if (!l || !c) return;
            // Next cell of the row, like a spreadsheet.
            const row = l.list.filter((n) => n.cell?.tablix === c.tablix && n.cell.row === c.row && n.item.type === 'Textbox');
            const next = row[row.findIndex((n) => n.id === node.id) + (e.shiftKey ? -1 : 1)];
            if (next) setTimeout(() => editText(next.id), 0);
          }
        }}
      />
    </div>
  );
}
