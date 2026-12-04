import { memo, useDeferredValue, useEffect, useMemo, useState } from 'react';
import { ChevronRight, Image as ImageIcon, Minus, PanelBottom, PanelTop, Plus, Search, Square, Table2, Type, Variable, X } from 'lucide-react';
import type { BandModel, ItemModel } from '../host';
import { addItem, apply, bindField, fieldExpr, insertionParent, itemOf, openExpression, pickImage, select, selectedItems, toggleSelect } from '../state/actions';
import { textOf } from '../state/layout';
import { get, set, useStore } from '../state/store';
import type { LeftTab } from '../state/store';
import { FIELD_MIME } from './Canvas';
import { useTheValues } from './valuesContext';

const ICON: Record<string, typeof Type> = { Textbox: Type, Rectangle: Square, Line: Minus, Image: ImageIcon, Tablix: Table2 };

export function LeftPanel() {
  const tab = useStore((s) => s.leftTab);
  const issues = useStore((s) => s.doc?.model.issues.filter((i) => i.severity !== 'info').length ?? 0);
  const [query, setQuery] = useState('');
  const q = useDeferredValue(query.trim().toLowerCase());
  const tabs: [LeftTab, string][] = [['outline', 'Outline'], ['fields', 'Data'], ['issues', issues ? `Issues ${issues}` : 'Issues']];
  return (
    <div className="panel left">
      <div className="tabs" role="tablist">
        {tabs.map(([id, label]) => (
          <button key={id} type="button" role="tab" aria-selected={tab === id} className={tab === id ? 'on' : ''} onClick={() => set({ leftTab: id })}>{label}</button>
        ))}
      </div>
      {tab !== 'issues' && (
        <div className="search">
          <Search size={13} />
          <input value={query} placeholder={tab === 'outline' ? 'Find an item or expression' : 'Find a field or parameter'} spellCheck={false} onChange={(e) => setQuery(e.target.value)} onKeyDown={(e) => { e.stopPropagation(); if (e.key === 'Escape') setQuery(''); }} />
          {query && <button type="button" className="icon-btn" title="Clear" onClick={() => setQuery('')}><X size={12} /></button>}
        </div>
      )}
      <div className="panel-scroll">
        {tab === 'outline' && <Outline q={q} />}
        {tab === 'fields' && <Fields q={q} />}
        {tab === 'issues' && <Issues />}
      </div>
    </div>
  );
}

// ---- outline -----------------------------------------------------------------------------------------------------

const childrenOf = (i: ItemModel): ItemModel[] => [
  ...(i.children ?? []),
  ...(i.tablix?.headerCells ?? []).flatMap((h) => (h.item ? [h.item] : [])),
  ...(i.tablix?.rows ?? []).flatMap((r) => r.cells.flatMap((c) => (c.item ? [c.item] : []))),
];

const isBlank = (i: ItemModel) => i.type === 'Textbox' && textOf(i) === '';

const matches = (i: ItemModel, q: string): boolean =>
  i.name.toLowerCase().includes(q) || (i.type === 'Textbox' && textOf(i).toLowerCase().includes(q)) || (i.value ?? '').toLowerCase().includes(q) || (i.hidden ?? '').toLowerCase().includes(q);

const anyMatch = (i: ItemModel, q: string): boolean => matches(i, q) || childrenOf(i).some((c) => anyMatch(c, q));

function Outline({ q }: { q: string }) {
  const model = useStore((s) => s.doc?.model);
  const selection = useStore((s) => s.selection);
  // Branches leading to the selection are opened.
  const [open, setOpen] = useState<Set<string>>(() => new Set(['header', 'body', 'footer']));
  useEffect(() => {
    const id = selection[0];
    if (!id) return;
    const path: string[] = [];
    let i = itemOf(id);
    while (i) {
      const p = i.parent.includes('@') ? i.parent.slice(0, i.parent.lastIndexOf('@')) : i.parent;
      path.push(p);
      i = itemOf(p);
    }
    setOpen((o) => (path.every((p) => o.has(p)) ? o : new Set([...o, ...path])));
    requestAnimationFrame(() => document.querySelector(`.tree [data-tree="${CSS.escape(id)}"]`)?.scrollIntoView({ block: 'nearest' }));
  }, [selection]);
  if (!model) return null;
  const toggle = (id: string) => setOpen((o) => { const n = new Set(o); if (!n.delete(id)) n.add(id); return n; });
  const visible = model.bands.filter((b) => !q || b.items.some((i) => anyMatch(i, q)));
  return (
    <div className="tree" role="tree">
      {visible.map((b) => <Band key={b.id} band={b} open={open} toggle={toggle} q={q} selection={selection} />)}
      {visible.length === 0 && <p className="empty">Nothing matches.</p>}
    </div>
  );
}

const BAND_NAME = { header: 'Page header', body: 'Body', footer: 'Page footer' };

function Band({ band, open, toggle, q, selection }: { band: BandModel; open: Set<string>; toggle: (id: string) => void; q: string; selection: string[] }) {
  const isOpen = open.has(band.id) || !!q;
  const Icon = band.id === 'footer' ? PanelBottom : PanelTop;
  return (
    <>
      <div className={`tree-row band-row${selection.includes(band.id) ? ' on' : ''}`} role="treeitem" aria-expanded={isOpen} onClick={() => select([band.id])}>
        <button type="button" className={`twist${isOpen ? ' open' : ''}`} tabIndex={-1} aria-label="Expand" onClick={(e) => { e.stopPropagation(); toggle(band.id); }}><ChevronRight size={12} /></button>
        <Icon size={13} />
        <span>{BAND_NAME[band.id]}</span>
      </div>
      {isOpen && band.items.map((i) => <TreeItem key={i.id} item={i} depth={1} open={open} toggle={toggle} q={q} selection={selection} />)}
    </>
  );
}

const TreeItem = memo(function TreeItem({ item, depth, open, toggle, q, selection }: { item: ItemModel; depth: number; open: Set<string>; toggle: (id: string) => void; q: string; selection: string[] }) {
  if (q && !anyMatch(item, q)) return null;
  const on = selection.includes(item.id);
  if (!q && item.inCell && isBlank(item) && !on) return null; // empty cells are noise
  const kids = childrenOf(item);
  const isOpen = open.has(item.id) || !!q;
  const Icon = ICON[item.type] ?? Square;
  const text = item.type === 'Textbox' ? textOf(item).replace(/\s+/g, ' ') : item.type === 'Image' ? item.value ?? '' : '';
  return (
    <>
      <div
        className={`tree-row${on ? ' on' : ''}${item.hidden?.trim().toLowerCase() === 'true' ? ' dim' : ''}`}
        data-tree={item.id}
        role="treeitem"
        aria-selected={on}
        style={{ paddingLeft: 6 + depth * 12 }}
        title={text ? `${item.name}\n${text}` : item.name}
        onClick={(e) => (e.ctrlKey || e.shiftKey ? toggleSelect(item.id) : select([item.id], true))}
        onContextMenu={(e) => { e.preventDefault(); if (!get().selection.includes(item.id)) select([item.id]); set({ menu: { x: e.clientX, y: e.clientY, target: item.id } }); }}
      >
        {kids.length > 0 ? <button type="button" className={`twist${isOpen ? ' open' : ''}`} tabIndex={-1} aria-label="Expand" onClick={(e) => { e.stopPropagation(); toggle(item.id); }}><ChevronRight size={12} /></button> : <i className="twist" />}
        <Icon size={13} />
        <span>{item.name}</span>
        {text && <small>{shorten(text)}</small>}
      </div>
      {isOpen && kids.map((c) => <TreeItem key={c.id} item={c} depth={depth + 1} open={open} toggle={toggle} q={q} selection={selection} />)}
    </>
  );
});

const shorten = (t: string) => {
  const m = t.match(/^=\s*(?:First\s*\(\s*)?Fields!(\w+)\.Value/i);
  return m ? `[${m[1]}]` : t.slice(0, 60);
};

// ---- data ------------------------------------------------------------------------------------------------------------

function Fields({ q }: { q: string }) {
  const model = useStore((s) => s.doc?.model);
  const selection = useStore((s) => s.selection);
  const v = useTheValues();
  const used = useMemo(() => {
    const set = new Set<string>();
    const scan = (s?: string) => { for (const m of (s ?? '').matchAll(/Fields!(\w+)/g)) set.add(m[1]); };
    for (const n of v?.layout.list ?? []) {
      scan(textOf(n.item));
      scan(n.item.value);
      scan(n.item.hidden);
      Object.values(n.item.style).forEach(scan);
    }
    return set;
  }, [v?.layout]);
  if (!model) return null;
  const target = selection.length === 1 ? itemOf(selection[0]) : undefined;
  const canBind = target?.type === 'Textbox' || target?.type === 'Image' || (selection[0]?.includes('@') ?? false);

  const insert = (expr: string, name: string, field?: { name: string; dataset: string }) => {
    if (canBind && field) bindField(selection[0], field.name, field.dataset);
    else if (canBind) void apply([{ type: 'text', id: selection[0], text: expr }], 'Set text');
    else void addItem('Textbox', { text: field ? fieldExpr(insertionParent(), field.name, field.dataset) : expr, name });
  };

  const sample = (field: string) => {
    const row = v?.values.context(undefined).row;
    let x = row?.[field];
    if (x === null || x === undefined || x === '') {
      const ds = Object.values(v?.values.context(undefined).datasets ?? {})[0] ?? [];
      x = ds.map((r) => r[field]).find((y) => y !== null && y !== undefined && y !== '');
    }
    if (x instanceof Date) return x.toLocaleDateString();
    const s = x === null || x === undefined ? '' : String(x);
    return s.length > 60 && /^[A-Za-z0-9+/=]+$/.test(s) ? '(image)' : s;
  };

  return (
    <div className="data-list">
      <p className="hint">{canBind ? 'Click a field to put it in the selected text box, or drag it onto the page.' : 'Drag a field onto the page, or click to add it.'}</p>
      {model.dataSets.map((ds) => {
        const fields = ds.fields.filter((f) => !q || f.name.toLowerCase().includes(q) || (f.source ?? '').toLowerCase().includes(q));
        const groups = new Map<string, typeof fields>();
        for (const f of fields) {
          const k = f.dataItem ?? '';
          (groups.get(k) ?? groups.set(k, []).get(k)!).push(f);
        }
        return (
          <details key={ds.name} open>
            <summary>{ds.name} <small>{fields.length}</small><AddField dataset={ds.name} /></summary>
            {[...groups].map(([g, list]) => (
              <details key={g} className="sub" open={groups.size < 3 || !!q || list.length < 60}>
                <summary>{g || 'Fields'} <small>{list.length}</small></summary>
                {list.slice(0, q ? 100 : 400).map((f) => (
                  <Chip key={f.name} label={f.name} type={f.type} hint={[f.source && `AL: ${f.source}`, sample(f.name)].filter(Boolean).join('\n')} sample={sample(f.name)} unused={!used.has(f.name)}
                    payload={{ field: f.name, dataset: ds.name, name: f.name, image: f.type === 'Byte[]' }}
                    onClick={() => insert('', f.name, { name: f.name, dataset: ds.name })} />
                ))}
              </details>
            ))}
          </details>
        );
      })}
      {model.parameters.length > 0 && (
        <details open={!!q || model.parameters.length < 30}>
          <summary>Parameters <small>{model.parameters.length}</small></summary>
          {model.parameters.filter((p) => !q || p.name.toLowerCase().includes(q)).map((p) => (
            <Chip key={p.name} label={p.name} type="" hint="" sample={String(v?.values.context(undefined).parameters?.[p.name] ?? '')} payload={{ expr: `=Parameters!${p.name}.Value`, name: p.name }} onClick={() => insert(`=Parameters!${p.name}.Value`, p.name)} />
          ))}
        </details>
      )}
      <details open={!!q}>
        <summary>Built-in</summary>
        {[['Page number', '=Globals!PageNumber'], ['Total pages', '=Globals!TotalPages'], ['Page x / y', '=Globals!PageNumber & " / " & Globals!TotalPages'], ['Execution time', '=Globals!ExecutionTime'], ['Report name', '=Globals!ReportName'], ['User', '=User!UserID']].filter(([l]) => !q || l.toLowerCase().includes(q)).map(([l, e]) => (
          <Chip key={l} label={l} type="" hint={e} sample="" payload={{ expr: e, name: l.replace(/\W/g, '') }} onClick={() => insert(e, l.replace(/\W/g, ''))} />
        ))}
      </details>
      <details open={!!q}>
        <summary>Images <small>{model.images.length}</small><AddImage /></summary>
        {model.images.filter((i) => !q || i.name.toLowerCase().includes(q)).map((i) => (
          <div key={i.name} className="chip" draggable onDragStart={(e) => e.dataTransfer.setData(FIELD_MIME, JSON.stringify({ expr: i.name, name: i.name, image: true }))} title={`${Math.round(i.bytes / 1024)} KB`}>
            <ImageIcon size={12} />
            <span>{i.name}</span>
            <button type="button" className="icon-btn" title={`Remove ${i.name} from the report`} onClick={() => void apply([{ type: 'removeImage', name: i.name }], 'Remove image')}><X size={12} /></button>
          </div>
        ))}
        {model.images.length === 0 && <p className="hint">Embedded images (logos, stamps) are stored in the layout itself.</p>}
      </details>
      {model.code !== undefined && <details><summary>VB code</summary><button type="button" className="btn small" onClick={() => set({ dialog: { kind: 'code' } })}>Open code</button></details>}
    </div>
  );
}

function Chip({ label, type, hint, sample, payload, onClick, unused }: { label: string; type: string; hint: string; sample: string; payload: object; onClick: () => void; unused?: boolean }) {
  const t = { Decimal: '1.0', Int32: '123', Int64: '123', Boolean: '☑', DateTime: 'date', 'Byte[]': 'img', String: 'abc' }[type] ?? '';
  return (
    <div className={`chip${unused ? ' unused' : ''}`} draggable role="button" tabIndex={0} title={[label, hint, unused ? 'Not used in this layout' : ''].filter(Boolean).join('\n')}
      onDragStart={(e) => { e.dataTransfer.setData(FIELD_MIME, JSON.stringify(payload)); e.dataTransfer.effectAllowed = 'copy'; }}
      onClick={onClick}
      onKeyDown={(e) => e.key === 'Enter' && onClick()}>
      {t ? <i className="type">{t}</i> : <Variable size={12} />}
      <span>{label}</span>
      {sample && <small>{sample}</small>}
    </div>
  );
}

function AddField({ dataset }: { dataset: string }) {
  return (
    <button type="button" className="icon-btn" title="Add a field that AL will provide" onClick={(e) => {
      e.preventDefault();
      openExpression('New field name', '', (v) => void apply([{ type: 'addField', dataSet: dataset, fields: v.split(/[\s,;]+/).filter(Boolean) }], 'Add field'));
    }}><Plus size={12} /></button>
  );
}

function AddImage() {
  return (
    <button type="button" className="icon-btn" title="Embed an image file" onClick={(e) => {
      e.preventDefault();
      pickImage({}, selectedItems().find((i) => i.type === 'Image')?.id);
    }}><Plus size={12} /></button>
  );
}

// ---- issues ------------------------------------------------------------------------------------------------------------

function Issues() {
  const issues = useStore((s) => s.doc?.model.issues) ?? [];
  const render = useStore((s) => s.render);
  const all = [
    ...(render?.errors ?? []).map((m) => ({ severity: 'error' as const, message: m.message, itemId: m.itemId })),
    ...issues,
    ...(render?.warnings ?? []).map((m) => ({ severity: 'warning' as const, message: m.message, itemId: m.itemId })),
  ];
  if (all.length === 0) return <p className="empty">No problems found.</p>;
  return (
    <ul className="issues">
      {all.map((i, n) => (
        <li key={n} className={i.severity}>
          <button type="button" disabled={!i.itemId || !itemOf(i.itemId)} onClick={() => i.itemId && select([i.itemId], true)}>
            {i.itemId && <b>{i.itemId}</b>}
            {i.message}
          </button>
        </li>
      ))}
    </ul>
  );
}
