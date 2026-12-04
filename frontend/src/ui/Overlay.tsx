import { useMemo } from 'react';
import type { CSSProperties } from 'react';
import type { ReportModel } from '../host';
import { flatMembers, offsets, pxToUnit } from '../state/layout';
import type { Box, Layout } from '../state/layout';
import { useStore } from '../state/store';

const HANDLES = ['nw', 'n', 'ne', 'e', 'se', 's', 'sw', 'w'] as const;
const CURSOR: Record<string, string> = { nw: 'nwse-resize', se: 'nwse-resize', ne: 'nesw-resize', sw: 'nesw-resize', n: 'ns-resize', s: 'ns-resize', e: 'ew-resize', w: 'ew-resize' };

const at = (b: Box): CSSProperties => ({ left: b.x, top: b.y, width: b.w, height: b.h });

/** Everything drawn over the sheet: selection, handles, table tracks, guides. Sizes are divided by the zoom to stay constant on screen. */
export function Overlay({ model, layout, zoom }: { model: ReportModel; layout: Layout; zoom: number }) {
  const selection = useStore((s) => s.selection);
  const drag = useStore((s) => s.drag);
  const hover = useStore((s) => s.hover);
  const track = useStore((s) => s.track);
  const z = 1 / zoom;

  const boxOf = (id: string): Box | undefined => drag?.boxes[id] ?? layout.nodes.get(id)?.box ?? layout.cells.get(id)?.box;
  const single = selection.length === 1 ? layout.nodes.get(selection[0]) : undefined;

  // The table whose rows and columns can be handled: the selected one, or the one around the selected cell.
  const tablixId = useMemo(() => {
    for (const id of selection) {
      const n = layout.nodes.get(id);
      if (n?.item.type === 'Tablix') return n.id;
      const c = layout.cells.get(id);
      if (c) return c.tablix;
      if (n) for (let i = n.path.length - 1; i >= 0; i--) if (layout.nodes.get(n.path[i])?.item.type === 'Tablix') return n.path[i];
    }
    return null;
  }, [selection, layout]);

  return (
    <div className="overlay" style={{ '--z': z } as CSSProperties}>
      {hover && !selection.includes(hover) && boxOf(hover) && <div className="hover-box" style={at(boxOf(hover)!)} />}
      {drag?.parent && layout.nodes.get(drag.parent) && <div className="drop-box" style={at(layout.nodes.get(drag.parent)!.box)} />}

      {tablixId && layout.nodes.get(tablixId) && !drag && <Tracks layout={layout} id={tablixId} z={z} />}

      {selection.map((id) => {
        const b = boxOf(id);
        if (!b) return null;
        const n = layout.nodes.get(id);
        const isTablix = n?.item.type === 'Tablix';
        return <div key={id} data-sel={id} className={`sel-box${isTablix ? ' tablix' : ''}${track ? ' faint' : ''}`} style={at(b)} />;
      })}

      {track && <TrackBox layout={layout} {...track} />}

      {single && !single.item.inCell && !track && boxOf(single.id) && (
        <Handles box={boxOf(single.id)!} z={z} line={single.item.type === 'Line'} tablix={single.item.type === 'Tablix'} />
      )}

      {drag?.guides.map((g, i) => (
        <div key={i} className="guide" style={g.axis === 'x' ? { left: g.at, top: g.from, height: g.to - g.from, width: z } : { top: g.at, left: g.from, width: g.to - g.from, height: z }} />
      ))}

      {drag && Object.keys(drag.boxes).length > 0 && <DragLabel model={model} layout={layout} boxes={drag.boxes} z={z} />}
    </div>
  );
}

function DragLabel({ model, layout, boxes, z }: { model: ReportModel; layout: Layout; boxes: Record<string, Box>; z: number }) {
  const id = Object.keys(boxes)[0];
  const b = boxes[id];
  const n = layout.nodes.get(id);
  if (!n) return null;
  const parent = layout.nodes.get(n.item.parent)?.box ?? layout.bands.find((v) => v.id === n.item.parent)?.box ?? { x: 0, y: 0 };
  const u = (v: number) => pxToUnit(v, model.unit);
  return (
    <div className="drag-label" style={{ left: b.x, top: b.y + b.h + 6 * z, transform: `scale(${z})` }}>
      {u(b.x - parent.x)}, {u(b.y - parent.y)} · {u(b.w)} × {u(b.h)} {model.unit}
    </div>
  );
}

function Handles({ box, z, line, tablix }: { box: Box; z: number; line: boolean; tablix: boolean }) {
  const list = line ? (['nw', 'se'] as const) : tablix ? (['e', 's', 'se'] as const) : HANDLES;
  const s = 8 * z;
  return (
    <>
      {list.map((h) => {
        const x = h.includes('w') ? 0 : h.includes('e') ? box.w : box.w / 2;
        const y = h.includes('n') ? 0 : h.includes('s') ? box.h : box.h / 2;
        // Too small for the middle handles: they would cover the item.
        if (!line && h.length === 1 && ((h === 'n' || h === 's') ? box.w : box.h) < 22 * z) return null;
        return <div key={h} className="handle" data-handle={h} style={{ left: box.x + x - s / 2, top: box.y + y - s / 2, width: s, height: s, cursor: CURSOR[h] }} />;
      })}
    </>
  );
}

function TrackBox({ layout, tablix, axis, index, count }: { layout: Layout; tablix: string; axis: 'row' | 'col'; index: number; count: number }) {
  const n = layout.nodes.get(tablix);
  const t = n?.item.tablix;
  if (!n || !t) return null;
  const xs = offsets(t.columns.map((c) => c.px), t.bodyX);
  const ys = offsets(t.rows.map((r) => r.height.px), t.bodyY);
  const b: Box = axis === 'col'
    ? { x: n.box.x + xs[index], y: n.box.y, w: (xs[index + count] ?? xs[xs.length - 1]) - xs[index], h: n.box.h }
    : { x: n.box.x, y: n.box.y + ys[index], w: n.box.w, h: (ys[index + count] ?? ys[ys.length - 1]) - ys[index] };
  return <div className="track-box" style={at(b)} />;
}

/** Report Builder style handles around a table: click to select a track, drag a divider to resize. */
function Tracks({ layout, id, z }: { layout: Layout; id: string; z: number }) {
  const track = useStore((s) => s.track);
  const n = layout.nodes.get(id)!;
  const t = n.item.tablix!;
  const xs = offsets(t.columns.map((c) => c.px), t.bodyX);
  const ys = offsets(t.rows.map((r) => r.height.px), t.bodyY);
  const bar = 13 * z;
  const gap = 2 * z;
  const { x, y } = n.box;
  const flat = flatMembers(t.rowMembers);
  const groupOf = (row: number) => flat.filter(({ m }) => m.group && row >= m.first && row < m.first + m.count).length;
  const detail = (row: number) => flat.some(({ m }) => m.group && m.groupExpressions.length === 0 && row >= m.first && row < m.first + m.count);
  return (
    <>
      <div className="grip" data-grip={id} title={`${n.item.name}: drag to move, click to select`} style={{ left: x - bar - gap, top: y - bar - gap, width: bar, height: bar }} />
      {t.columns.map((c, i) => (
        <div
          key={'c' + i}
          className={`track-bar${track?.tablix === id && track.axis === 'col' && i >= track.index && i < track.index + track.count ? ' on' : ''}`}
          data-track={`${id}|col|${i}`}
          title={`Column ${i + 1}: ${c.raw}`}
          style={{ left: x + xs[i], top: y - bar - gap, width: c.px, height: bar }}
        />
      ))}
      {t.rows.map((r, i) => {
        const depth = groupOf(i);
        return (
          <div
            key={'r' + i}
            className={`track-bar row${depth ? ' grouped' : ''}${track?.tablix === id && track.axis === 'row' && i >= track.index && i < track.index + track.count ? ' on' : ''}`}
            data-track={`${id}|row|${i}`}
            title={`Row ${i + 1}: ${r.height.raw}${depth ? detail(i) ? ', repeats for each record' : ', repeats with its group' : ''}`}
            style={{ left: x - bar - gap, top: y + ys[i], width: bar, height: r.height.px }}
          >
            {depth > 0 && r.height.px * (1 / z) > 10 && <i>{detail(i) ? '≡' : '⌊'}</i>}
          </div>
        );
      })}
      {t.columns.map((_, i) => (
        <div key={'cd' + i} className="divider col" data-divider={`${id}|col|${i}`} title="Drag to resize. Shift: keep the table width" style={{ left: x + xs[i + 1] - 3 * z, top: y - bar - gap, width: 6 * z, height: n.box.h + bar + gap }} />
      ))}
      {t.rows.map((_, i) => (
        <div key={'rd' + i} className="divider row" data-divider={`${id}|row|${i}`} title="Drag to resize" style={{ left: x - bar - gap, top: y + ys[i + 1] - 2.5 * z, width: n.box.w + bar + gap, height: 5 * z }} />
      ))}
    </>
  );
}
