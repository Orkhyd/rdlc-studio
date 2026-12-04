import type { DataState, FilterModel, ItemModel, MemberModel, ReportModel, Row, RunModel } from '../host';
import { createCodeHost, evaluate, formatValue } from '../expr/index.ts';
import type { ExprContext, ExprValue } from '../expr/index.ts';
import { membersFor, textOf } from './layout';
import type { Layout, Node } from './layout';

// Evaluates what the canvas shows. The PDF preview is the truth; this keeps the design surface readable.

/** culture: format region of the print the data comes from (what BC passes as User!Language). */
export interface Datasets { sets: Record<string, Row[]>; parameters: Record<string, unknown>; culture?: string }

export function parseData(data: DataState | null, model: ReportModel): Datasets {
  const out: Datasets = { sets: {}, parameters: {} };
  for (const p of model.parameters) out.parameters[p.name] = p.default ?? p.name;
  if (!data) return out;
  let raw: Record<string, unknown>;
  try {
    raw = JSON.parse(data.json) as Record<string, unknown>;
  } catch {
    return out;
  }
  Object.assign(out.parameters, (raw.$parameters as Record<string, unknown>) ?? {});
  if (typeof raw.$culture === 'string') out.culture = raw.$culture;
  const allTypes = (raw.$types ?? {}) as Record<string, Record<string, string>>;
  for (const ds of model.dataSets) {
    const key = Object.keys(raw).find((k) => k.toLowerCase() === ds.name.toLowerCase());
    const rows = (key ? raw[key] : undefined) as Row[] | undefined;
    const types = new Map(ds.fields.map((f) => [f.dataField.toLowerCase(), f]));
    // The data says what it holds: a date BC sent as text stays text.
    const dataTypes = new Map(Object.entries(allTypes[key ?? ds.name] ?? {}).map(([k, t]) => [k.toLowerCase(), t]));
    const isDate = (k: string, v: string) => {
      const t = dataTypes.get(k.toLowerCase());
      return t ? t === 'System.DateTime' : /^\d{4}-\d{2}-\d{2}/.test(v);
    };
    out.sets[ds.name] = (rows ?? []).map((r) => {
      const row: Row = {};
      for (const [k, v] of Object.entries(r)) {
        const f = types.get(k.toLowerCase());
        row[f?.name ?? k] = f?.type === 'DateTime' && typeof v === 'string' && v && isDate(k, v) ? new Date(v) : v;
      }
      return row;
    });
  }
  return out;
}

const ops: Record<string, (c: number) => boolean> = {
  Equal: (c) => c === 0,
  NotEqual: (c) => c !== 0,
  GreaterThan: (c) => c > 0,
  GreaterThanOrEqual: (c) => c >= 0,
  LessThan: (c) => c < 0,
  LessThanOrEqual: (c) => c <= 0,
};

function compare(a: unknown, b: unknown): number {
  const blank = (v: unknown) => v === null || v === undefined || v === '';
  if (blank(a) && blank(b)) return 0;
  const num = (v: unknown) => (typeof v === 'boolean' ? (v ? 1 : 0) : typeof v === 'number' ? v : typeof v === 'string' && v.trim() !== '' && !Number.isNaN(Number(v)) ? Number(v) : blank(v) ? 0 : NaN);
  const x = num(a);
  const y = num(b);
  if (!Number.isNaN(x) && !Number.isNaN(y)) return x - y;
  const s = String(a ?? '');
  const t = String(b ?? '');
  return s === t ? 0 : s < t ? -1 : 1;
}

export interface Scope { rows: Row[]; row: Row | undefined; scopes: Record<string, Row[]> }

export interface Values {
  /** Evaluated text of each run, by "itemId/p/r". */
  text(node: Node, p: number, r: number, run: RunModel): { text: string; error?: string };
  /** Style value with expressions resolved. */
  style(node: Node, key: string, raw: string | undefined): string | undefined;
  hidden(node: Node): boolean;
  raw(node: Node, source: string): { value: ExprValue; text: string; error?: string };
  context(node: Node | undefined): ExprContext;
}

const expr = (s: string) => s.trimStart();

/** Same order as the engine: the chosen culture, the layout's own fixed language, the region of the data, French. */
export function buildValues(model: ReportModel, layout: Layout, data: Datasets, chosen = ''): Values {
  const culture = chosen || (model.language && !model.language.startsWith('=') ? model.language : '') || data.culture || 'fr-FR';
  const code = createCodeHost(model.code);
  const firstSet = model.dataSets[0]?.name ?? '';
  const allRows = data.sets[firstSet] ?? [];
  const itemValues = new Map<string, string>();

  const base: ExprContext = {
    datasets: data.sets,
    parameters: data.parameters,
    parameterLabels: data.parameters,
    globals: { PageNumber: 1, TotalPages: 1, OverallPageNumber: 1, OverallTotalPages: 1, ReportName: '', ReportFolder: '', ExecutionTime: new Date(), 'RenderFormat.Name': 'PDF', 'RenderFormat.IsInteractive': false },
    user: { UserID: 'USER', Language: culture },
    variables: {},
    reportItems: (name) => {
      const n = layout.nodes.get(name);
      if (!n) return '';
      if (itemValues.has(name)) return itemValues.get(name);
      itemValues.set(name, ''); // breaks cycles
      const v = evaluate(expr(textOf(n.item)), contextOf(n));
      itemValues.set(name, v.ok ? (v.value as string) : '');
      return itemValues.get(name);
    },
    code,
    culture,
  };

  const scopeCache = new Map<string, Scope>();
  const passes = (rows: Row[], filters: FilterModel[], scopes: Record<string, Row[]>) => {
    if (filters.length === 0) return rows;
    return rows.filter((row, i) =>
      filters.every((f) => {
        const ctx = { ...base, row, rows, scopes, rowNumber: i + 1 };
        const l = evaluate(expr(f.expression), ctx);
        if (!l.ok) return true;
        const vals = f.values.map((v) => {
          const r = evaluate(expr(v), ctx);
          const raw = r.ok ? r.value : v;
          return f.dataType === 'Boolean' && typeof raw === 'string' ? raw.toLowerCase() === 'true' : raw;
        });
        if (f.operator === 'In') return vals.some((v) => compare(l.value, v) === 0);
        if (f.operator === 'Between') return compare(l.value, vals[0]) >= 0 && compare(l.value, vals[1]) <= 0;
        if (f.operator === 'Like') return evaluate(`=a Like b`, ctx).ok ? true : String(l.value ?? '').includes(String(vals[0] ?? '').replaceAll('*', ''));
        const op = ops[f.operator];
        return op ? op(compare(l.value, vals[0])) : true;
      }),
    );
  };

  const groupRows = (rows: Row[], m: MemberModel, scopes: Record<string, Row[]>): Row[] => {
    const kept = passes(rows, m.filters, scopes);
    if (!m.group) return kept;
    if (m.groupExpressions.length === 0) return kept.slice(0, 1);
    const key = (row: Row) => m.groupExpressions.map((g) => String(evaluate(expr(g), { ...base, row, rows: kept, scopes }).value ?? '')).join('\u0001');
    const groups = new Map<string, Row[]>();
    for (const row of kept) {
      const k = key(row);
      const g = groups.get(k);
      if (g) g.push(row);
      else groups.set(k, [row]);
    }
    // The first instance that is not hidden by its own member.
    for (const g of groups.values()) {
      if (m.hidden && evaluate(expr(m.hidden), { ...base, row: g[0], rows: g, scopes: { ...scopes, [m.group]: g } }).value === true) continue;
      return g;
    }
    return groups.values().next().value ?? [];
  };

  function tablixScope(node: Node): Scope {
    const key = node.id;
    const hit = scopeCache.get(key);
    if (hit) return hit;
    const outer = scopeOf(node);
    const t = node.item.tablix!;
    const nested = node.path.some((p) => layout.nodes.get(p)?.item.type === 'Tablix');
    const source = nested ? outer.rows : data.sets[node.item.dataSet ?? firstSet] ?? allRows;
    const rows = passes(source, t.filters, outer.scopes);
    const s: Scope = { rows, row: rows[0], scopes: { ...outer.scopes, [node.item.name]: rows } };
    scopeCache.set(key, s);
    return s;
  }

  /** Rows an item sees: its table's, narrowed to the first instance of the groups around its row. */
  function scopeOf(node: Node): Scope {
    let cellNode: Node | undefined = node;
    while (cellNode && !cellNode.cell) {
      const parent: string | undefined = cellNode.path[cellNode.path.length - 1];
      cellNode = parent ? layout.nodes.get(parent) : undefined;
    }
    if (!cellNode?.cell) return { rows: allRows, row: allRows[0], scopes: { ...data.sets } };
    const { tablix, row, area } = cellNode.cell;
    const key = `${tablix}@${area}${row}`;
    const hit = scopeCache.get(key);
    if (hit) return hit;
    const tn = layout.nodes.get(tablix)!;
    let s = tablixScope(tn);
    if (area === 'body') {
      for (const m of membersFor(tn.item.tablix!.rowMembers, row)) {
        if (!m.group) continue;
        const rows = groupRows(s.rows, m, s.scopes);
        s = { rows, row: rows[0], scopes: { ...s.scopes, [m.group]: rows } };
      }
    }
    scopeCache.set(key, s);
    return s;
  }

  function contextOf(node: Node | undefined): ExprContext {
    if (!node) return { ...base, rows: allRows, row: allRows[0], scopes: { ...data.sets } };
    const s = scopeOf(node);
    return { ...base, rows: s.rows, row: s.row, scopes: s.scopes, rowNumber: 1 };
  }

  // Classic BC layouts push header values through Code.SetData in hidden text boxes: run those first, in order.
  for (const n of layout.list) {
    const sources = [n.item.hidden, ...(n.item.paragraphs ?? []).flatMap((p) => p.runs.map((r) => r.value))];
    for (const src of sources) if (src && /Code\.\s*Set\w*\s*\(/i.test(src)) evaluate(expr(src), contextOf(n));
  }

  const memo = new Map<string, { text: string; error?: string }>();
  return {
    context: contextOf,
    text(node, p, r, run) {
      const key = `${node.id}/${p}/${r}`;
      const hit = memo.get(key);
      if (hit) return hit;
      const src = expr(run.value);
      let out: { text: string; error?: string };
      if (!src.startsWith('=')) out = { text: run.value };
      else {
        const v = evaluate(src, contextOf(node));
        if (!v.ok) out = { text: '#Error', error: v.error };
        else {
          const f = run.style.Format;
          const fmt = f?.startsWith('=') ? String(evaluate(f, contextOf(node)).value ?? '') : f;
          // Like the engine, the Format property leaves text alone: only numbers and dates are formatted.
          out = { text: typeof v.value === 'string' ? v.text : formatValue(v.value as ExprValue, fmt, culture) };
        }
      }
      memo.set(key, out);
      return out;
    },
    style(node, _key, raw) {
      if (raw === undefined) return undefined;
      const src = expr(raw);
      if (!src.startsWith('=')) return raw;
      const v = evaluate(src, contextOf(node));
      return v.ok && v.value !== null && v.value !== undefined ? String(v.value) : undefined;
    },
    hidden(node) {
      const h = node.item.hidden;
      if (!h) return false;
      const src = expr(h);
      if (!src.startsWith('=')) return src.trim().toLowerCase() === 'true';
      const v = evaluate(src, contextOf(node));
      return v.ok && (v.value === true || String(v.value).toLowerCase() === 'true');
    },
    raw(node, source) {
      const v = evaluate(expr(source), contextOf(node));
      return { value: v.value, text: v.ok ? v.text : '', error: v.ok ? undefined : v.error };
    },
  };
}

/** Columns that only exist to feed images. */
export const isBlob = (item: ItemModel) => item.type === 'Image' && item.source === 'Database';
