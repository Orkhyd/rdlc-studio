import type { BandId, HeaderCellModel, ItemModel, MemberModel, ReportModel, TablixModel } from '../host';

export interface Box { x: number; y: number; w: number; h: number }

export interface Node {
  id: string;
  item: ItemModel;
  /** Absolute position on the sheet, zoom 1. */
  box: Box;
  band: BandId;
  /** Enclosing item ids, outermost first. */
  path: string[];
  /** Cell the item sits in. A row header stands for the body rows beside it, a column header for the columns under it. */
  cell?: { tablix: string; row: number; col: number; colSpan: number; rowSpan?: number; area: 'body' | 'corner' | 'row' | 'column' };
}

export interface CellBox { id: string; tablix: string; row: number; col: number; colSpan: number; box: Box; band: BandId }

export interface BandBox { id: BandId; box: Box; label: string }

export interface Layout {
  nodes: Map<string, Node>;
  /** Document order. */
  list: Node[];
  cells: Map<string, CellBox>;
  bands: BandBox[];
  width: number;
  height: number;
}

export const BAND_TAB = 18;
const LABELS: Record<BandId, string> = { header: 'Page header', body: 'Body', footer: 'Page footer' };

export function buildLayout(model: ReportModel): Layout {
  const nodes = new Map<string, Node>();
  const list: Node[] = [];
  const cells = new Map<string, CellBox>();
  const bands: BandBox[] = [];

  const visit = (item: ItemModel, ox: number, oy: number, band: BandId, path: string[], cell?: Node['cell']) => {
    const box = { x: ox + item.left.px, y: oy + item.top.px, w: item.width.px, h: item.height.px };
    const node: Node = { id: item.id, item, box, band, path, cell };
    nodes.set(item.id, node);
    list.push(node);
    const inner = [...path, item.id];
    item.children?.forEach((c) => visit(c, box.x, box.y, band, inner));
    const t = item.tablix;
    if (!t) return;
    for (const h of t.headerCells)
      if (h.item) visit(h.item, box.x + h.x, box.y + h.y, band, inner, headerCell(item.id, t, h));
    const xs = offsets(t.columns.map((c) => c.px), t.bodyX);
    let y = t.bodyY;
    t.rows.forEach((r, row) => {
      for (const c of r.cells) {
        const id = `${item.id}@${row},${c.col}`;
        const cbox = { x: box.x + xs[c.col], y: box.y + y, w: xs[c.col + c.colSpan] - xs[c.col], h: r.height.px };
        cells.set(id, { id, tablix: item.id, row, col: c.col, colSpan: c.colSpan, box: cbox, band });
        if (c.item) visit(c.item, cbox.x, cbox.y, band, inner, { tablix: item.id, row, col: c.col, colSpan: c.colSpan, area: 'body' });
      }
      y += r.height.px;
    });
  };

  let y = 0;
  let width = model.bodyWidth.px;
  for (const b of model.bands) {
    y += BAND_TAB;
    bands.push({ id: b.id, label: LABELS[b.id], box: { x: 0, y, w: model.bodyWidth.px, h: b.height.px } });
    for (const i of b.items) visit(i, 0, y, b.id, []);
    y += b.height.px;
  }
  for (const n of list) width = Math.max(width, n.box.x + n.box.w);
  return { nodes, list, cells, bands, width, height: y };
}

/** Body rows (row header) or columns (column header) a header cell lines up with. */
function headerCell(tablix: string, t: TablixModel, h: HeaderCellModel): NonNullable<Node['cell']> {
  const along = (sizes: number[], start: number, from: number, size: number) => {
    const at = offsets(sizes, start);
    const hit: number[] = [];
    for (let i = 0; i < sizes.length; i++) if (at[i] < from + size - 0.5 && at[i + 1] > from + 0.5) hit.push(i);
    return hit;
  };
  if (h.area === 'row') {
    const rows = along(t.rows.map((r) => r.height.px), t.bodyY, h.y, h.h);
    if (rows.length) return { tablix, row: rows[0], rowSpan: rows.length, col: -1, colSpan: 1, area: 'row' };
  }
  if (h.area === 'column') {
    const cols = along(t.columns.map((c) => c.px), t.bodyX, h.x, h.w);
    if (cols.length) return { tablix, row: -1, col: cols[0], colSpan: cols.length, area: 'column' };
  }
  return { tablix, row: -1, col: -1, colSpan: 1, area: h.area };
}

export function offsets(sizes: number[], start = 0): number[] {
  const out = [start];
  for (const s of sizes) out.push(out[out.length - 1] + s);
  return out;
}

export const union = (boxes: Box[]): Box => {
  const x = Math.min(...boxes.map((b) => b.x));
  const y = Math.min(...boxes.map((b) => b.y));
  return { x, y, w: Math.max(...boxes.map((b) => b.x + b.w)) - x, h: Math.max(...boxes.map((b) => b.y + b.h)) - y };
};

export const intersects = (a: Box, b: Box) => a.x < b.x + b.w && b.x < a.x + a.w && a.y < b.y + b.h && b.y < a.y + a.h;
export const contains = (a: Box, x: number, y: number) => x >= a.x && x <= a.x + a.w && y >= a.y && y <= a.y + a.h;

/** Innermost container (rectangle or band) under a point, ignoring the dragged items and their content. */
export function containerAt(l: Layout, x: number, y: number, ignore: Set<string>): { id: string; x: number; y: number; band: BandId } | null {
  for (let i = l.list.length - 1; i >= 0; i--) {
    const n = l.list[i];
    if (n.item.type !== 'Rectangle' || ignore.has(n.id) || n.path.some((p) => ignore.has(p))) continue;
    if (contains(n.box, x, y)) return { id: n.id, x: n.box.x, y: n.box.y, band: n.band };
  }
  for (const b of l.bands)
    if (y >= b.box.y - BAND_TAB && y <= b.box.y + b.box.h) return { id: b.id, x: 0, y: b.box.y, band: b.id };
  const last = l.bands[l.bands.length - 1];
  return last && y > last.box.y ? { id: last.id, x: 0, y: last.box.y, band: last.id } : null;
}

/** Origin of the coordinate system an item is positioned in. */
export function originOf(l: Layout, parent: string): { x: number; y: number } {
  const n = l.nodes.get(parent);
  if (n) return { x: n.box.x, y: n.box.y };
  const b = l.bands.find((v) => v.id === parent);
  return b ? { x: b.box.x, y: b.box.y } : { x: 0, y: 0 };
}

export function membersFor(members: MemberModel[], index: number): MemberModel[] {
  for (const m of members)
    if (index >= m.first && index < m.first + m.count) return [m, ...membersFor(m.members, index)];
  return [];
}

export const flatMembers = (members: MemberModel[], depth = 0): { m: MemberModel; depth: number }[] =>
  members.flatMap((m) => [{ m, depth }, ...flatMembers(m.members, depth + 1)]);

export const tablixWidth = (t: TablixModel) => t.bodyX + t.columns.reduce((a, c) => a + c.px, 0);

export function textOf(item: ItemModel): string {
  return (item.paragraphs ?? []).map((p) => p.runs.map((r) => r.value).join('')).join('\n');
}

/** Text with one run per paragraph can be edited as plain text without losing formatting. */
export const isSimpleText = (item: ItemModel) => (item.paragraphs ?? []).every((p) => p.runs.length <= 1);

export function pxToUnit(px: number, unit: string, decimals = 2): string {
  const v = unit === 'in' ? px / 96 : unit === 'mm' ? (px / 96) * 25.4 : unit === 'pt' ? px * 0.75 : (px / 96) * 2.54;
  return String(Math.round(v * 10 ** decimals) / 10 ** decimals);
}

/** Drag lattice: 1 mm, or 1/20 inch. */
export const gridPx = (unit: string) => (unit === 'in' ? 4.8 : 96 / 25.4);
