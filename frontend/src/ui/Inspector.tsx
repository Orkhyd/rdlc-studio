import { useMemo } from 'react';
import type { ReactNode } from 'react';
import {
  AlignCenter, AlignCenterHorizontal, AlignCenterVertical, AlignEndHorizontal, AlignEndVertical, AlignHorizontalSpaceAround, AlignJustify, AlignLeft, AlignRight, AlignStartHorizontal, AlignStartVertical,
  AlignVerticalJustifyCenter, AlignVerticalJustifyEnd, AlignVerticalJustifyStart, AlignVerticalSpaceAround, ArrowDownToLine, ArrowUpToLine, Bold, Code, Columns3, Copy, FunctionSquare, Italic, Plus, Rows3,
  Sparkles, Trash2, Underline, X,
} from 'lucide-react';
import { host } from '../host';
import type { FilterModel, ItemModel, MemberModel, ReportModel, SortModel, Style } from '../host';
import { align, apply, currentCell, tableSpot, deleteSelection, duplicateSelection, editExpression, editText, insertColumn, insertRow, mergeRight, openExpression, order, pickImage, select, selectTrack, sendToAi, setProps, setStyle, splitCell, toggleStyle } from '../state/actions';
import type { Align, TableSpot } from '../state/actions';
import { flatMembers, isSimpleText, textOf } from '../state/layout';
import { fail, set, useStore } from '../state/store';
import { Check, ColorInput, ExprInput, Field, IconButton, Section, Select, TextInput } from './controls';
import { useTheValues } from './valuesContext';

const SIZES = ['6pt', '7pt', '7.5pt', '8pt', '9pt', '10pt', '11pt', '12pt', '14pt', '16pt', '18pt', '20pt', '24pt', '28pt', '36pt'];
const FONTS = ['Segoe UI', 'Arial', 'Calibri', 'Verdana', 'Tahoma', 'Times New Roman', 'Courier New', 'Consolas'];
const FORMATS = [{ value: '', label: 'General' }, 'N2', 'N0', '#,##0.00', '#,##0.##', '0.00%', 'C2', 'd', 'dd/MM/yyyy', 'dd/MM/yy', 'dd MMMM yyyy', 'HH:mm'];
const BORDER_STYLES = ['None', 'Solid', 'Dashed', 'Dotted', 'Double'];

export function Inspector() {
  const v = useTheValues();
  const selection = useStore((s) => s.selection);
  const track = useStore((s) => s.track);
  if (!v) return null;
  const items = selection.map((id) => v.layout.nodes.get(id)?.item).filter((i): i is ItemModel => !!i);
  let body: ReactNode;
  if (track && v.layout.nodes.get(track.tablix)) body = <TrackPanel model={v.model} tablix={v.layout.nodes.get(track.tablix)!.item} axis={track.axis} index={track.index} count={track.count} />;
  else if (items.length > 0) body = <ItemsPanel items={items} model={v.model} />;
  else if (selection[0] && v.layout.cells.has(selection[0])) body = <EmptyCell id={selection[0]} />;
  else body = <ReportPanel model={v.model} band={selection[0]} />;
  return <div className="panel right"><div className="panel-scroll">{body}</div></div>;
}

// ---- shared values of a selection -----------------------------------------------------------------------------------

interface Shared { value: string; mixed: boolean }

function shared(list: (string | undefined)[]): Shared {
  const first = list[0] ?? '';
  return { value: first, mixed: list.some((x) => (x ?? '') !== first) };
}

const RUN = new Set(['FontFamily', 'FontSize', 'FontWeight', 'FontStyle', 'TextDecoration', 'Color', 'Format']);
const PARA = new Set(['TextAlign', 'LineHeight']);

function styleOf(i: ItemModel, key: string): (string | undefined)[] {
  if (i.type === 'Textbox' && RUN.has(key)) return (i.paragraphs ?? []).flatMap((p) => p.runs.map((r) => r.style[key] ?? i.style[key]));
  if (i.type === 'Textbox' && PARA.has(key)) return (i.paragraphs ?? []).map((p) => p.style[key] ?? i.style[key]);
  return [i.style[key]];
}

const sharedStyle = (items: ItemModel[], key: string) => shared(items.flatMap((i) => styleOf(i, key)));

function usePalette(): string[] {
  const v = useTheValues();
  return useMemo(() => {
    const count = new Map<string, number>();
    const add = (s: Style) => {
      for (const [k, c] of Object.entries(s)) if (/Color$/.test(k) && c && !c.startsWith('=') && !/^(transparent|notransparent)$/i.test(c)) count.set(c, (count.get(c) ?? 0) + 1);
    };
    for (const n of v?.layout.list ?? []) {
      add(n.item.style);
      n.item.paragraphs?.forEach((p) => p.runs.forEach((r) => add(r.style)));
    }
    const seen = new Set<string>();
    return [...count].sort((a, b) => b[1] - a[1]).map(([c]) => c).filter((c) => !seen.has(c.toLowerCase()) && seen.add(c.toLowerCase())).slice(0, 16);
  }, [v?.layout]);
}

function useFonts(): string[] {
  const v = useTheValues();
  return useMemo(() => {
    const used = new Set<string>();
    for (const n of v?.layout.list ?? []) n.item.paragraphs?.forEach((p) => p.runs.forEach((r) => r.style.FontFamily && !r.style.FontFamily.startsWith('=') && used.add(r.style.FontFamily)));
    return [...used, ...FONTS.filter((f) => !used.has(f))];
  }, [v?.layout]);
}

// ---- items --------------------------------------------------------------------------------------------------------------

function ItemsPanel({ items, model }: { items: ItemModel[]; model: ReportModel }) {
  const one = items.length === 1 ? items[0] : null;
  const ids = items.map((i) => i.id);
  const free = items.filter((i) => !i.inCell);
  const texts = items.filter((i) => i.type === 'Textbox');
  return (
    <>
      <div className="insp-head">
        {one ? (
          <div className="name-row">
            <span className="badge">{one.type === 'Tablix' ? 'Table' : one.type}</span>
            <TextInput value={one.name} onCommit={(name) => void apply([{ type: 'rename', id: one.id, name }], 'Rename', { select: true })} />
          </div>
        ) : <div className="name-row"><span className="badge">{items.length} items</span></div>}
        <div className="row tight">
          <IconButton icon={<Sparkles size={14} />} label="AI" title="Send this item and its XML to your AI assistant" onClick={() => void sendToAi()} />
          <IconButton icon={<Code size={14} />} label="XML" title="Show in the XML" onClick={() => void host.reveal(ids[0]).catch(fail)} />
          <span className="grow" />
          <IconButton icon={<Copy size={14} />} title="Duplicate (Ctrl+D)" disabled={free.length === 0} onClick={duplicateSelection} />
          <IconButton icon={<ArrowUpToLine size={14} />} title="Bring to front" disabled={free.length === 0} onClick={() => order('front')} />
          <IconButton icon={<ArrowDownToLine size={14} />} title="Send to back" disabled={free.length === 0} onClick={() => order('back')} />
          <IconButton icon={<Trash2 size={14} />} title={items.every((i) => i.inCell) ? 'Clear (Del)' : 'Delete (Del)'} onClick={() => void deleteSelection()} />
        </div>
        {one && <Crumbs item={one} />}
      </div>

      {free.length > 1 && <AlignSection />}
      {one?.type === 'Textbox' && <TextSection item={one} />}
      {one?.type === 'Image' && <ImageSection item={one} model={model} />}
      {one?.type === 'Tablix' && <TablixSection item={one} model={model} />}
      {items.some((i) => i.inCell) && <CellSection items={items} model={model} />}
      {texts.length > 0 && <FontSection items={texts} />}
      <FillSection items={items} />
      {free.length === items.length && one && <PositionSection item={one} model={model} />}
      <BehaviourSection items={items} />
    </>
  );
}

function Crumbs({ item }: { item: ItemModel }) {
  const v = useTheValues();
  const n = v?.layout.nodes.get(item.id);
  if (!n || (n.path.length === 0 && !n.cell)) return null;
  return (
    <nav className="crumbs" aria-label="Containers">
      {n.path.map((p) => <button key={p} type="button" className="link" onClick={() => select([p])}>{p}</button>)}
      {n.cell && n.cell.area === 'body' && <span>row {n.cell.row + 1}, column {n.cell.col + 1}</span>}
      {n.cell?.area === 'row' && n.cell.row >= 0 && <span>header of {span('row', n.cell.row, n.cell.rowSpan ?? 1)}</span>}
      {n.cell?.area === 'column' && n.cell.col >= 0 && <span>header of {span('column', n.cell.col, n.cell.colSpan)}</span>}
    </nav>
  );
}

function AlignSection() {
  const b = (k: Align, icon: ReactNode, title: string) => <IconButton icon={icon} title={title} onClick={() => align(k)} />;
  return (
    <Section title="Align (to the first selected)">
      <div className="row tight wrap">
        {b('left', <AlignStartVertical size={15} />, 'Left edges')}
        {b('center', <AlignCenterVertical size={15} />, 'Centres')}
        {b('right', <AlignEndVertical size={15} />, 'Right edges')}
        {b('top', <AlignStartHorizontal size={15} />, 'Top edges')}
        {b('middle', <AlignCenterHorizontal size={15} />, 'Middles')}
        {b('bottom', <AlignEndHorizontal size={15} />, 'Bottom edges')}
        {b('sameWidth', <Columns3 size={15} />, 'Same width')}
        {b('sameHeight', <Rows3 size={15} />, 'Same height')}
        {b('spaceX', <AlignHorizontalSpaceAround size={15} />, 'Space evenly, horizontally')}
        {b('spaceY', <AlignVerticalSpaceAround size={15} />, 'Space evenly, vertically')}
      </div>
    </Section>
  );
}

function TextSection({ item }: { item: ItemModel }) {
  const v = useTheValues();
  const node = v?.layout.nodes.get(item.id);
  const text = textOf(item);
  const isExpr = text.trimStart().startsWith('=');
  const result = isExpr && node && v ? v.values.raw(node, text) : null;
  if (!isSimpleText(item)) {
    return (
      <Section title="Text">
        <p className="hint">Mixed formats: each part keeps its own.</p>
        {item.paragraphs!.map((p, pi) => (
          <div key={pi} className="runs">
            {p.runs.map((r, ri) => (
              <ExprInput key={ri} value={r.value} placeholder="empty"
                onCommit={(t) => void apply([{ type: 'run', id: item.id, paragraph: pi, run: ri, text: t }], 'Edit text')}
                onExpr={() => openExpression(`${item.name}, part ${ri + 1}`, r.value, (t) => void apply([{ type: 'run', id: item.id, paragraph: pi, run: ri, text: t }], 'Edit text'), item.id)} />
            ))}
          </div>
        ))}
      </Section>
    );
  }
  return (
    <Section title="Text" extra={<IconButton icon={<FunctionSquare size={14} />} title="Expression editor (F4)" onClick={() => editExpression(item.id)} />}>
      <TextArea key={item.id} value={text} onCommit={(t) => void apply([{ type: 'text', id: item.id, text: t }], `Edit ${item.name}`)} onDoubleClick={() => editText(item.id)} />
      {result && <p className={`result${result.error ? ' bad' : ''}`} title="Evaluated with the sample data">{result.error ? result.error : result.text === '' ? '(blank)' : result.text}</p>}
    </Section>
  );
}

function TextArea({ value, onCommit }: { value: string; onCommit: (v: string) => void; onDoubleClick?: () => void }) {
  return (
    <textarea
      key={value}
      className={`box-text${value.trimStart().startsWith('=') ? ' mono' : ''}`}
      defaultValue={value}
      rows={Math.min(8, Math.max(2, value.split('\n').length, Math.ceil(value.length / 34)))}
      spellCheck={false}
      placeholder="Text, or = for an expression"
      onBlur={(e) => e.target.value !== value && onCommit(e.target.value)}
      onKeyDown={(e) => {
        e.stopPropagation();
        if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) e.currentTarget.blur();
        if (e.key === 'Escape') {
          e.currentTarget.value = value;
          e.currentTarget.blur();
        }
      }}
    />
  );
}

function StyleField({ items, label, prop, list, options, step, wide }: { items: ItemModel[]; label: string; prop: string; list?: string[]; options?: (string | { value: string; label: string })[]; step?: number; wide?: boolean }) {
  const s = sharedStyle(items, prop);
  const ids = items.map((i) => i.id);
  const commit = (v: string) => void setStyle(ids, { [prop]: v || null });
  const listId = list ? 'list-' + prop.replace('.', '-') : undefined;
  return (
    <Field label={label} wide={wide}>
      {(id) => options && !s.value.trimStart().startsWith('=') ? (
        <div className="with-fx">
          <Select id={id} value={s.value} mixed={s.mixed} options={options} onChange={commit} />
          <button type="button" className="fx" title="Edit as expression" onClick={() => openExpression(label, s.value, commit, ids[0])}><FunctionSquare size={13} /></button>
        </div>
      ) : (
        <>
          <ExprInput id={id} value={s.mixed ? '' : s.value} mixed={s.mixed} list={listId} step={step} onCommit={commit} onExpr={() => openExpression(label, s.value, commit, ids[0])} />
          {list && <datalist id={listId}>{list.map((x) => <option key={x} value={x} />)}</datalist>}
        </>
      )}
    </Field>
  );
}

function ColorField({ items, label, prop, none }: { items: ItemModel[]; label: string; prop: string; none?: string }) {
  const palette = usePalette();
  const s = sharedStyle(items, prop);
  const ids = items.map((i) => i.id);
  return (
    <Field label={label}>
      {(id) => <ColorInput id={id} value={s.mixed ? '' : s.value} mixed={s.mixed} none={none} swatches={palette} onCommit={(v) => void setStyle(ids, { [prop]: v })} onExpr={() => openExpression(label, s.value, (v) => void setStyle(ids, { [prop]: v || null }), ids[0])} />}
    </Field>
  );
}

function FontSection({ items }: { items: ItemModel[] }) {
  const fonts = useFonts();
  const ids = items.map((i) => i.id);
  const is = (prop: string, v: string) => {
    const s = sharedStyle(items, prop);
    return !s.mixed && s.value.toLowerCase() === v.toLowerCase();
  };
  const alignTo = (v: string) => void setStyle(ids, { TextAlign: is('TextAlign', v) ? null : v });
  const valign = (v: string) => void setStyle(ids, { VerticalAlign: v === 'Top' ? null : v });
  return (
    <Section title="Font">
      <div className="row tight wrap">
        <IconButton icon={<Bold size={15} />} title="Bold (Ctrl+B)" active={is('FontWeight', 'Bold')} onClick={() => toggleStyle('FontWeight', 'Bold', 'Normal')} />
        <IconButton icon={<Italic size={15} />} title="Italic (Ctrl+I)" active={is('FontStyle', 'Italic')} onClick={() => toggleStyle('FontStyle', 'Italic', 'Normal')} />
        <IconButton icon={<Underline size={15} />} title="Underline (Ctrl+U)" active={is('TextDecoration', 'Underline')} onClick={() => toggleStyle('TextDecoration', 'Underline', 'None')} />
        <i className="sep" />
        <IconButton icon={<AlignLeft size={15} />} title="Left" active={is('TextAlign', 'Left')} onClick={() => alignTo('Left')} />
        <IconButton icon={<AlignCenter size={15} />} title="Centre" active={is('TextAlign', 'Center')} onClick={() => alignTo('Center')} />
        <IconButton icon={<AlignRight size={15} />} title="Right" active={is('TextAlign', 'Right')} onClick={() => alignTo('Right')} />
        <IconButton icon={<AlignJustify size={15} />} title="General: numbers right, text left" active={is('TextAlign', 'General') || is('TextAlign', '')} onClick={() => void setStyle(ids, { TextAlign: null })} />
        <i className="sep" />
        <IconButton icon={<AlignVerticalJustifyStart size={15} />} title="Top" active={is('VerticalAlign', 'Top') || is('VerticalAlign', '')} onClick={() => valign('Top')} />
        <IconButton icon={<AlignVerticalJustifyCenter size={15} />} title="Middle" active={is('VerticalAlign', 'Middle')} onClick={() => valign('Middle')} />
        <IconButton icon={<AlignVerticalJustifyEnd size={15} />} title="Bottom" active={is('VerticalAlign', 'Bottom')} onClick={() => valign('Bottom')} />
      </div>
      <div className="grid2">
        <StyleField items={items} label="Family" prop="FontFamily" list={fonts} />
        <StyleField items={items} label="Size" prop="FontSize" list={SIZES} step={0.5} />
        <ColorField items={items} label="Colour" prop="Color" none="black" />
        <StyleField items={items} label="Weight" prop="FontWeight" options={[{ value: '', label: 'Default' }, 'Light', 'Normal', 'Medium', 'SemiBold', 'Bold', 'ExtraBold']} />
        <StyleField items={items} label="Format" prop="Format" list={FORMATS.map((f) => (typeof f === 'string' ? f : f.value)).filter(Boolean)} wide />
        <StyleField items={items} label="Line height" prop="LineHeight" step={0.5} />
        <StyleField items={items} label="Direction" prop="WritingMode" options={[{ value: '', label: 'Horizontal' }, 'Vertical', 'Rotate270']} />
      </div>
    </Section>
  );
}

function FillSection({ items }: { items: ItemModel[] }) {
  const palette = usePalette();
  const ids = items.map((i) => i.id);
  const line = items.every((i) => i.type === 'Line');
  const text = items.some((i) => i.type === 'Textbox' || i.type === 'Image');
  const sides = ['TopBorder', 'BottomBorder', 'LeftBorder', 'RightBorder'] as const;
  const has = (s: string) => items.every((i) => /solid|dash|dot|double/i.test(i.style[`${s}.Style`] ?? i.style['Border.Style'] ?? ''));
  const color = sharedStyle(items, 'Border.Color');
  const width = sharedStyle(items, 'Border.Width');
  const style = sharedStyle(items, 'Border.Style');
  const toggle = (s: string) => {
    const on = has(s);
    const base = items[0].style;
    void setStyle(ids, on ? { [`${s}.Style`]: 'None' } : { [`${s}.Style`]: 'Solid', [`${s}.Color`]: base['Border.Color'] ?? null, [`${s}.Width`]: base['Border.Width'] ?? null }, 'Border');
  };
  const setAll = (key: 'Style' | 'Color' | 'Width', v: string | null) => {
    // One value for the whole border: sides that said otherwise follow.
    const patch: Record<string, string | null> = { [`Border.${key}`]: v };
    for (const s of sides) if (items.some((i) => i.style[`${s}.${key}`] !== undefined)) patch[`${s}.${key}`] = null;
    void setStyle(ids, patch, 'Border');
  };
  return (
    <Section title={line ? 'Line' : 'Fill and border'}>
      {!line && <ColorField items={items} label="Fill" prop="BackgroundColor" />}
      {!line && (
        <div className="field">
          <label>Sides</label>
          <div className="row tight">
            {sides.map((s) => <button key={s} type="button" className={`side ${s}${has(s) ? ' on' : ''}`} title={s.replace('Border', '') + ' border'} aria-pressed={has(s)} onClick={() => toggle(s)} />)}
            <button type="button" className="side all" title="All sides" onClick={() => setAll('Style', 'Solid')} />
            <button type="button" className="side none" title="No border" onClick={() => setAll('Style', 'None')} />
          </div>
        </div>
      )}
      <div className="grid2">
        <Field label="Style">{(id) => <Select id={id} value={style.value || 'None'} mixed={style.mixed} options={line ? BORDER_STYLES.slice(1) : BORDER_STYLES} onChange={(v) => setAll('Style', v)} />}</Field>
        <Field label="Width">{(id) => <TextInput id={id} value={width.mixed ? '' : width.value} mixed={width.mixed} placeholder="1pt" step={0.25} onCommit={(v) => setAll('Width', v || null)} />}</Field>
        <Field label="Colour">{(id) => <ColorInput id={id} value={color.mixed ? '' : color.value} mixed={color.mixed} none="black" swatches={palette} onCommit={(v) => setAll('Color', v)} onExpr={() => openExpression('Border colour', color.value, (v) => setAll('Color', v || null), ids[0])} />}</Field>
      </div>
      {text && (
        <div className="field">
          <label>Padding</label>
          <div className="pads">
            {(['Left', 'Top', 'Right', 'Bottom'] as const).map((s) => {
              const p = sharedStyle(items, 'Padding' + s);
              return <TextInput key={s} value={p.mixed ? '' : p.value} mixed={p.mixed} placeholder={s} step={0.5} onCommit={(v) => void setStyle(ids, { ['Padding' + s]: v || null }, 'Padding')} />;
            })}
          </div>
        </div>
      )}
    </Section>
  );
}

function PositionSection({ item, model }: { item: ItemModel; model: ReportModel }) {
  const put = (k: string) => (v: string) => void setProps([item.id], { [k]: v }, 'Move');
  const step = model.unit === 'in' ? 0.05 : 0.1;
  return (
    <Section title="Position and size">
      <div className="grid2">
        <Field label="Left">{(id) => <TextInput id={id} value={item.left.raw} step={step} onCommit={put('Left')} />}</Field>
        <Field label="Top">{(id) => <TextInput id={id} value={item.top.raw} step={step} onCommit={put('Top')} />}</Field>
        {item.type === 'Tablix' ? (
          <p className="hint wide">A table is as large as its columns and rows.</p>
        ) : (
          <>
            <Field label="Width">{(id) => <TextInput id={id} value={item.width.raw} step={step} onCommit={put('Width')} />}</Field>
            <Field label="Height">{(id) => <TextInput id={id} value={item.height.raw} step={step} onCommit={put('Height')} />}</Field>
          </>
        )}
      </div>
    </Section>
  );
}

function ImageSection({ item, model }: { item: ItemModel; model: ReportModel }) {
  const set = (p: Record<string, string | null>) => void setProps([item.id], p, 'Image');
  return (
    <Section title="Image">
      <div className="grid2">
        <Field label="Source">{(id) => <Select id={id} value={item.source ?? 'Embedded'} options={['Embedded', 'Database', 'External']} onChange={(v) => set({ Source: v, Value: v === 'Embedded' ? model.images[0]?.name ?? '' : '' })} />}</Field>
        <Field label="Sizing">{(id) => <Select id={id} value={item.sizing ?? 'AutoSize'} options={[{ value: 'FitProportional', label: 'Fit, keep ratio' }, { value: 'Fit', label: 'Stretch' }, { value: 'Clip', label: 'Clip' }, { value: 'AutoSize', label: 'Original size' }]} onChange={(v) => set({ Sizing: v })} />}</Field>
        <Field label="Image" wide>
          {(id) => item.source === 'Embedded' && !item.value?.startsWith('=')
            ? <Select id={id} value={item.value ?? ''} options={model.images.map((i) => i.name)} onChange={(v) => set({ Value: v, MIMEType: model.images.find((i) => i.name === v)?.mimeType ?? null })} />
            : <ExprInput id={id} value={item.value ?? ''} placeholder="=Fields!Picture.Value" onCommit={(v) => set({ Value: v })} onExpr={() => editExpression(item.id)} />}
        </Field>
      </div>
      <button type="button" className="btn small" onClick={() => pickImage({}, item.id)}>Use a file…</button>
    </Section>
  );
}

function BehaviourSection({ items }: { items: ItemModel[] }) {
  const ids = items.map((i) => i.id);
  const hidden = shared(items.map((i) => i.hidden));
  const texts = items.filter((i) => i.type === 'Textbox');
  const one = items.length === 1 ? items[0] : null;
  const flag = (key: 'canGrow' | 'canShrink', prop: string, label: string) => {
    const on = texts.every((i) => i[key]);
    return <Check label={label} checked={on} mixed={!on && texts.some((i) => i[key])} onChange={(v) => void setProps(texts.map((i) => i.id), { [prop]: String(v) })} />;
  };
  const pageBreaks = items.every((i) => i.type === 'Rectangle' || i.type === 'Tablix');
  return (
    <Section title="Behaviour" open={false}>
      <Field label="Hidden" wide>
        {(id) => <ExprInput id={id} value={hidden.mixed ? '' : hidden.value} mixed={hidden.mixed} placeholder="never" onCommit={(v) => void setProps(ids, { Hidden: v || null }, 'Visibility')} onExpr={() => openExpression('Hidden when', hidden.value, (v) => void setProps(ids, { Hidden: v || null }, 'Visibility'), ids[0])} />}
      </Field>
      <div className="row wrap">
        <Check label="Always hidden" checked={hidden.value.toLowerCase() === 'true'} mixed={hidden.mixed} onChange={(v) => void setProps(ids, { Hidden: v ? 'true' : null }, 'Visibility')} />
        {texts.length > 0 && flag('canGrow', 'CanGrow', 'Can grow')}
        {texts.length > 0 && flag('canShrink', 'CanShrink', 'Can shrink')}
        {items.every((i) => i.type !== 'Line' && i.type !== 'Image') && <Check label="Keep together" checked={items.every((i) => i.keepTogether)} onChange={(v) => void setProps(ids, { KeepTogether: v ? 'true' : null })} />}
      </div>
      {pageBreaks && (
        <Field label="Page break" wide>
          {(id) => <Select id={id} value={items[0].pageBreak ?? ''} options={[{ value: '', label: 'None' }, { value: 'Start', label: 'Before' }, { value: 'End', label: 'After' }, { value: 'StartAndEnd', label: 'Before and after' }]} onChange={(v) => void setProps(ids, { PageBreak: v || null })} />}
        </Field>
      )}
      {one && (
        <>
          <Field label="Tooltip" wide>{(id) => <ExprInput id={id} value={one.toolTip ?? ''} onCommit={(v) => void setProps(ids, { ToolTip: v })} onExpr={() => openExpression('Tooltip', one.toolTip ?? '', (v) => void setProps(ids, { ToolTip: v }), one.id)} />}</Field>
          {(one.type === 'Textbox' || one.type === 'Image') && <Field label="Link" wide>{(id) => <ExprInput id={id} value={one.hyperlink ?? ''} placeholder="https://…" onCommit={(v) => void setProps(ids, { Hyperlink: v })} onExpr={() => openExpression('Link', one.hyperlink ?? '', (v) => void setProps(ids, { Hyperlink: v }), one.id)} />}</Field>}
        </>
      )}
    </Section>
  );
}

// ---- tables ---------------------------------------------------------------------------------------------------------------

function EmptyCell({ id }: { id: string }) {
  return (
    <>
      <div className="insp-head"><div className="name-row"><span className="badge">Empty cell</span></div></div>
      <Section title="Put in this cell">
        <div className="row wrap">
          {[['Textbox', 'Text box'], ['Rectangle', 'Rectangle'], ['Image', 'Image'], ['Tablix', 'Table']].map(([t, l]) => (
            <button key={t} type="button" className="btn small" onClick={() => void apply([{ type: 'cellItem', id, itemType: t }], `Add ${l.toLowerCase()}`, { select: true })}>{l}</button>
          ))}
        </div>
      </Section>
    </>
  );
}

const span = (what: string, first: number, count: number) => (count > 1 ? `${what}s ${first + 1}-${first + count}` : `${what} ${first + 1}`);

/** A header cell stands for the body rows beside it (row header) or the columns under it (column header). */
function HeaderCellSection({ spot, model }: { spot: TableSpot; model: ReportModel }) {
  const v = useTheValues();
  const t = v?.layout.nodes.get(spot.tablix)?.item.tablix;
  if (!t) return null;
  const rows = spot.area === 'row';
  const first = rows ? spot.row : spot.col;
  const count = rows ? spot.rowSpan : spot.colSpan;
  const step = model.unit === 'in' ? 0.05 : 0.1;
  return (
    <Section title={rows ? 'Row header' : 'Column header'}>
      <div className="btn-grid">
        {rows ? (
          <>
            <button type="button" className="btn small" onClick={() => insertRow('above')}>Row above</button>
            <button type="button" className="btn small" onClick={() => insertRow('below')}>Row below</button>
          </>
        ) : (
          <>
            <button type="button" className="btn small" onClick={() => insertColumn('before')}>Column left</button>
            <button type="button" className="btn small" onClick={() => insertColumn('after')}>Column right</button>
          </>
        )}
      </div>
      {count === 1 && (
        <div className="grid2">
          {rows
            ? <Field label="Row height">{(id) => <TextInput id={id} value={t.rows[first]?.height.raw ?? ''} step={step} onCommit={(value) => void apply([{ type: 'track', id: spot.tablix, row: first, value }], 'Resize row')} />}</Field>
            : <Field label="Column width">{(id) => <TextInput id={id} value={t.columns[first]?.raw ?? ''} step={step} onCommit={(value) => void apply([{ type: 'track', id: spot.tablix, col: first, value }], 'Resize column')} />}</Field>}
        </div>
      )}
      <div className="row links">
        <button type="button" className="link" onClick={() => select([spot.tablix])}>Table</button>
        <button type="button" className="link" onClick={() => selectTrack({ tablix: spot.tablix, axis: rows ? 'row' : 'col', index: first, count })}>{span(rows ? 'Row' : 'Column', first, count)}</button>
      </div>
    </Section>
  );
}

function CellSection({ items, model }: { items: ItemModel[]; model: ReportModel }) {
  const v = useTheValues();
  const spot = tableSpot();
  if (spot && spot.area !== 'body') return <HeaderCellSection spot={spot} model={model} />;
  const cell = currentCell();
  const tab = cell && v?.layout.nodes.get(cell.tablix)?.item;
  if (!cell || !tab?.tablix) return null;
  const t = tab.tablix;
  const rows = new Set(items.map((i) => v?.layout.nodes.get(i.id)?.cell?.row));
  const inDetail = flatMembers(t.rowMembers).some(({ m }) => m.group && m.members.length === 0 && cell.row >= m.first && cell.row < m.first + m.count);
  const one = items.length === 1 ? items[0] : null;
  return (
    <Section title="Table cell">
      <div className="btn-grid">
        <button type="button" className="btn small" onClick={() => insertColumn('before')}>Column left</button>
        <button type="button" className="btn small" onClick={() => insertColumn('after')}>Column right</button>
        <button type="button" className="btn small" onClick={() => insertRow('above')}>Row above</button>
        <button type="button" className="btn small" onClick={() => insertRow('below')}>Row below</button>
        {inDetail && <button type="button" className="btn small" title="Printed once, above the repeated rows" onClick={() => insertRow('outsideAbove')}>Header above</button>}
        {inDetail && <button type="button" className="btn small" title="Printed once, under the repeated rows" onClick={() => insertRow('outsideBelow')}>Footer below</button>}
        {(items.length === 1 || rows.size === 1) && <button type="button" className="btn small" onClick={mergeRight}>{items.length > 1 ? 'Merge cells' : 'Merge with next'}</button>}
        {cell.colSpan > 1 && <button type="button" className="btn small" onClick={splitCell}>Split cell</button>}
        {one?.type === 'Textbox' && <button type="button" className="btn small" title="Lets the cell hold several items" onClick={() => void apply([{ type: 'cellItem', id: `${cell.tablix}@${cell.row},${cell.col}`, itemType: 'Rectangle' }], 'Add rectangle', { select: true })}>Into rectangle</button>}
      </div>
      <div className="grid2">
        <Field label="Column width">{(id) => <TextInput id={id} value={t.columns[cell.col]?.raw ?? ''} step={model.unit === 'in' ? 0.05 : 0.1} onCommit={(value) => void apply([{ type: 'track', id: cell.tablix, col: cell.col, value }], 'Resize column')} />}</Field>
        <Field label="Row height">{(id) => <TextInput id={id} value={t.rows[cell.row]?.height.raw ?? ''} step={model.unit === 'in' ? 0.05 : 0.1} onCommit={(value) => void apply([{ type: 'track', id: cell.tablix, row: cell.row, value }], 'Resize row')} />}</Field>
      </div>
      <div className="row links">
        <button type="button" className="link" onClick={() => select([cell.tablix])}>Table</button>
        <button type="button" className="link" onClick={() => selectTrack({ tablix: cell.tablix, axis: 'row', index: cell.row, count: 1 })}>Row {cell.row + 1}</button>
        <button type="button" className="link" onClick={() => selectTrack({ tablix: cell.tablix, axis: 'col', index: cell.col, count: cell.colSpan })}>Column {cell.col + 1}</button>
      </div>
    </Section>
  );
}

function TrackPanel({ model, tablix, axis, index, count }: { model: ReportModel; tablix: ItemModel; axis: 'row' | 'col'; index: number; count: number }) {
  const t = tablix.tablix!;
  const v = useTheValues();
  const col = axis === 'col';
  const size = col ? t.columns[index]?.raw : t.rows[index]?.height.raw;
  const ids = t.rows.flatMap((r, ri) => r.cells.filter((c) => (col ? c.col >= index && c.col < index + count : ri >= index && ri < index + count) && c.item).map((c) => c.item!));
  const members = flatMembers(col ? t.columnMembers : t.rowMembers).filter(({ m }) => index >= m.first && index < m.first + m.count).map(({ m }) => m);
  const leaf = members[members.length - 1];
  if (!size || !v) return null;
  const setSize = (value: string) => void apply(Array.from({ length: count }, (_, i) => (col ? { type: 'track', id: tablix.id, col: index + i, value } : { type: 'track', id: tablix.id, row: index + i, value })), col ? 'Resize column' : 'Resize row');
  const move = (d: number) => void apply([{ type: 'moveColumn', id: tablix.id, col: index, count: index + d }], 'Move column').then((ok) => ok && selectTrack({ tablix: tablix.id, axis: 'col', index: index + d, count: 1 }));
  const texts = ids.filter((i) => i.type === 'Textbox');
  return (
    <>
      <div className="insp-head">
        <div className="name-row"><span className="badge">{col ? 'Column' : 'Row'} {index + 1}{count > 1 ? `-${index + count}` : ''}</span><span className="muted ellipsis">{tablix.name}</span></div>
        <div className="row tight">
          <button type="button" className="link" onClick={() => select([tablix.id])}>Table properties</button>
          <span className="grow" />
          <IconButton icon={<Trash2 size={14} />} title={col ? 'Delete column (Del)' : 'Delete row (Del)'} onClick={() => void deleteSelection()} />
        </div>
      </div>
      <Section title="Layout">
        <Field label={col ? 'Width' : 'Height'}>{(id) => <TextInput id={id} value={size} step={model.unit === 'in' ? 0.05 : 0.1} onCommit={setSize} />}</Field>
        <div className="btn-grid">
          {col ? (
            <>
              <button type="button" className="btn small" onClick={() => insertColumn('before')}>Insert left</button>
              <button type="button" className="btn small" onClick={() => insertColumn('after')}>Insert right</button>
              {count === 1 && <button type="button" className="btn small" disabled={index === 0} onClick={() => move(-1)}>Move left</button>}
              {count === 1 && <button type="button" className="btn small" disabled={index >= t.columns.length - 1} onClick={() => move(1)}>Move right</button>}
            </>
          ) : (
            <>
              <button type="button" className="btn small" onClick={() => insertRow('above')}>Insert above</button>
              <button type="button" className="btn small" onClick={() => insertRow('below')}>Insert below</button>
              <button type="button" className="btn small" onClick={() => insertRow('outsideAbove')}>Above the group</button>
              <button type="button" className="btn small" onClick={() => insertRow('outsideBelow')}>Below the group</button>
            </>
          )}
        </div>
      </Section>
      {leaf && <MemberSection key={leaf.path} tablix={tablix} axis={axis === 'col' ? 'column' : 'row'} m={leaf} title={col ? 'Column behaviour' : 'Row behaviour'} />}
      {!col && members.filter((m) => m.group && m !== leaf).map((m) => <MemberSection key={m.path} tablix={tablix} axis="row" m={m} title={`Group ${m.group}`} />)}
      {texts.length > 0 && <FontSection items={texts} />}
      {ids.length > 0 && <FillSection items={ids} />}
    </>
  );
}

function MemberSection({ tablix, axis, m, title }: { tablix: ItemModel; axis: 'row' | 'column'; m: MemberModel; title: string }) {
  const put = (props: Record<string, string | null>, label = 'Table') => void apply([{ type: 'member', id: tablix.id, axis, path: m.path, props }], label);
  const exprs = (list: string[]) => void apply([{ type: 'member', id: tablix.id, axis, path: m.path, expressions: list }], 'Group');
  return (
    <Section title={title}>
      {m.group ? (
        <>
          <Field label="Group name" wide>{(id) => <TextInput id={id} value={m.group!} onCommit={(v) => put({ GroupName: v }, 'Rename group')} />}</Field>
          <div className="field wide">
            <label>Group on {m.groupExpressions.length === 0 && <span className="muted">(one per record)</span>}</label>
            <ExprList values={m.groupExpressions} onChange={exprs} title="Group expression" add="Add group expression" />
          </div>
          <FilterList filters={m.filters} onChange={(filters) => void apply([{ type: 'member', id: tablix.id, axis, path: m.path, filters }], 'Filter group')} />
          <SortList sort={m.sort} onChange={(sort) => void apply([{ type: 'member', id: tablix.id, axis, path: m.path, sort }], 'Sort group')} />
          {axis === 'row' && (
            <Field label="Page break" wide>
              {(id) => <Select id={id} value={m.pageBreak ?? ''} options={[{ value: '', label: 'None' }, { value: 'Between', label: 'Between instances' }, { value: 'Start', label: 'Before each' }, { value: 'End', label: 'After each' }, { value: 'StartAndEnd', label: 'Before and after each' }]} onChange={(v) => put({ PageBreak: v || null })} />}
            </Field>
          )}
        </>
      ) : (
        <>
          <div className="row wrap">
            <Check label="Repeat on every page" checked={m.repeatOnNewPage} onChange={(v) => put({ RepeatOnNewPage: v ? 'true' : null, ...(v && !m.keepWithGroup ? { KeepWithGroup: 'After' } : {}) })} />
          </div>
          {axis === 'row' && (
            <Field label="Keep with" wide>
              {(id) => <Select id={id} value={m.keepWithGroup ?? ''} options={[{ value: '', label: 'Nothing' }, { value: 'After', label: 'The rows below' }, { value: 'Before', label: 'The rows above' }]} onChange={(v) => put({ KeepWithGroup: v || null })} />}
            </Field>
          )}
        </>
      )}
      <Field label="Hidden" wide>
        {(id) => <ExprInput id={id} value={m.hidden ?? ''} placeholder="never" onCommit={(v) => put({ Hidden: v || null }, 'Visibility')} onExpr={() => openExpression('Hidden when', m.hidden ?? '', (v) => put({ Hidden: v || null }, 'Visibility'), tablix.id)} />}
      </Field>
      {axis === 'row' && <button type="button" className="btn small" onClick={() => openExpression('Group these rows by', '=Fields!', (v) => v.length > 8 && void apply([{ type: 'wrapGroup', id: tablix.id, axis: 'row', path: m.path, expressions: [v] }], 'Add group'), tablix.id)}>Add a parent group</button>}
    </Section>
  );
}

function TablixSection({ item, model }: { item: ItemModel; model: ReportModel }) {
  const t = item.tablix!;
  const put = (props: Record<string, string | null>) => void apply([{ type: 'tablix', id: item.id, props }], 'Table');
  const groups = flatMembers(t.rowMembers).filter(({ m }) => m.group);
  return (
    <>
      <Section title="Table">
        <div className="grid2">
          <Field label="Dataset" wide>{(id) => <Select id={id} value={item.dataSet ?? ''} options={[{ value: '', label: 'Inherited' }, ...model.dataSets.map((d) => d.name)]} onChange={(v) => put({ DataSetName: v || null })} />}</Field>
          <Field label="If there are no rows" wide>{(id) => <ExprInput id={id} value={t.noRowsMessage ?? ''} placeholder="nothing is printed" onCommit={(v) => put({ NoRowsMessage: v || null })} onExpr={() => openExpression('If there are no rows', t.noRowsMessage ?? '', (v) => put({ NoRowsMessage: v || null }), item.id)} />}</Field>
        </div>
        <div className="row wrap">
          <Check label="Keep on one page" checked={t.keepTogether} onChange={(v) => put({ KeepTogether: v ? 'true' : null })} />
          <Check label="Repeat column headers" checked={t.repeatColumnHeaders} onChange={(v) => put({ RepeatColumnHeaders: v ? 'true' : null })} />
        </div>
        <FilterList filters={t.filters} onChange={(filters) => void apply([{ type: 'tablix', id: item.id, filters }], 'Filter table')} />
        <SortList sort={t.sort} onChange={(sort) => void apply([{ type: 'tablix', id: item.id, sort }], 'Sort table')} />
      </Section>
      <Section title="Rows">
        <div className="rows-list">
          {t.rows.map((r, i) => {
            const g = groups.filter(({ m }) => i >= m.first && i < m.first + m.count);
            const inner = g[g.length - 1]?.m;
            return (
              <button key={i} type="button" className="link-row" onClick={() => selectTrack({ tablix: item.id, axis: 'row', index: i, count: 1 })}>
                <b>{i + 1}</b>
                <span>{inner ? (inner.groupExpressions.length === 0 ? 'each record' : `each ${inner.group}`) : 'once'}</span>
                <small>{r.height.raw}</small>
              </button>
            );
          })}
        </div>
      </Section>
    </>
  );
}

function ExprList({ values, onChange, title, add }: { values: string[]; onChange: (v: string[]) => void; title: string; add: string }) {
  return (
    <div className="expr-list">
      {values.map((x, i) => (
        <div key={i} className="row tight">
          <ExprInput value={x} onCommit={(v) => onChange(values.map((y, j) => (j === i ? v : y)).filter(Boolean))} onExpr={() => openExpression(title, x, (v) => onChange(values.map((y, j) => (j === i ? v : y)).filter(Boolean)))} />
          <IconButton icon={<X size={13} />} title="Remove" onClick={() => onChange(values.filter((_, j) => j !== i))} />
        </div>
      ))}
      <button type="button" className="link add" onClick={() => openExpression(title, '=Fields!', (v) => v.length > 8 && onChange([...values, v]))}><Plus size={12} />{add}</button>
    </div>
  );
}

const OPERATORS = [
  { value: 'Equal', label: '=' }, { value: 'NotEqual', label: '≠' }, { value: 'GreaterThan', label: '>' }, { value: 'GreaterThanOrEqual', label: '≥' }, { value: 'LessThan', label: '<' },
  { value: 'LessThanOrEqual', label: '≤' }, { value: 'Like', label: 'like' }, { value: 'In', label: 'in' }, { value: 'Between', label: 'between' },
];

function FilterList({ filters, onChange }: { filters: FilterModel[]; onChange: (f: FilterModel[]) => void }) {
  const put = (i: number, p: Partial<FilterModel>) => onChange(filters.map((f, j) => (j === i ? { ...f, ...p } : f)));
  return (
    <div className="field wide">
      <label>Filters</label>
      <div className="expr-list">
        {filters.map((f, i) => (
          <div key={i} className="filter">
            <ExprInput value={f.expression} onCommit={(v) => put(i, { expression: v })} onExpr={() => openExpression('Filter', f.expression, (v) => put(i, { expression: v }))} />
            <Select value={f.operator} options={OPERATORS} onChange={(v) => put(i, { operator: v })} />
            <ExprInput value={f.values[0] ?? ''} placeholder="blank" onCommit={(v) => put(i, { values: [v, ...f.values.slice(1)] })} onExpr={() => openExpression('Filter value', f.values[0] ?? '', (v) => put(i, { values: [v, ...f.values.slice(1)] }))} />
            <Select value={f.dataType ?? ''} options={[{ value: '', label: 'auto' }, 'Boolean', 'Integer', 'Float', 'DateTime', 'String']} onChange={(v) => put(i, { dataType: v || undefined })} />
            <IconButton icon={<X size={13} />} title="Remove filter" onClick={() => onChange(filters.filter((_, j) => j !== i))} />
          </div>
        ))}
        <button type="button" className="link add" onClick={() => openExpression('Filter on', '=Fields!', (v) => v.length > 8 && onChange([...filters, { expression: v, operator: 'NotEqual', values: [''] }]))}><Plus size={12} />Add filter</button>
      </div>
    </div>
  );
}

function SortList({ sort, onChange }: { sort: SortModel[]; onChange: (s: SortModel[]) => void }) {
  return (
    <div className="field wide">
      <label>Sort</label>
      <div className="expr-list">
        {sort.map((s, i) => (
          <div key={i} className="row tight">
            <ExprInput value={s.expression} onCommit={(v) => onChange(sort.map((y, j) => (j === i ? { ...y, expression: v } : y)))} onExpr={() => openExpression('Sort by', s.expression, (v) => onChange(sort.map((y, j) => (j === i ? { ...y, expression: v } : y))))} />
            <button type="button" className="btn small" title="Direction" onClick={() => onChange(sort.map((y, j) => (j === i ? { ...y, descending: !y.descending } : y)))}>{s.descending ? 'Z-A' : 'A-Z'}</button>
            <IconButton icon={<X size={13} />} title="Remove" onClick={() => onChange(sort.filter((_, j) => j !== i))} />
          </div>
        ))}
        <button type="button" className="link add" onClick={() => openExpression('Sort by', '=Fields!', (v) => v.length > 8 && onChange([...sort, { expression: v, descending: false }]))}><Plus size={12} />Add sort</button>
      </div>
    </div>
  );
}

// ---- report ------------------------------------------------------------------------------------------------------------------

const PAPERS: Record<string, [string, string]> = { 'A4 portrait': ['21cm', '29.7cm'], 'A4 landscape': ['29.7cm', '21cm'], 'A5 portrait': ['14.8cm', '21cm'], 'Letter portrait': ['8.5in', '11in'], 'Letter landscape': ['11in', '8.5in'] };

function ReportPanel({ model, band }: { model: ReportModel; band?: string }) {
  const page = (props: Record<string, string | null>) => void apply([{ type: 'page', props }], 'Page setup');
  const step = model.unit === 'in' ? 0.05 : 0.1;
  const p = model.page;
  const near = (a: string, b: { px: number }) => Math.abs(parsePx(a) - b.px) < 1;
  const paper = Object.keys(PAPERS).find((k) => near(PAPERS[k][0], p.width) && near(PAPERS[k][1], p.height)) ?? 'Custom';
  const bm = model.bands.find((b) => b.id === band);
  return (
    <>
      {bm && (
        <Section title={bm.id === 'header' ? 'Page header' : bm.id === 'footer' ? 'Page footer' : 'Body'}>
          <Field label="Height">{(id) => <TextInput id={id} value={bm.height.raw} step={step} onCommit={(Height) => void apply([{ type: 'band', id: bm.id, props: { Height } }], 'Resize')} />}</Field>
          {bm.id !== 'body' && (
            <div className="row wrap">
              <Check label="On the first page" checked={bm.printOnFirstPage} onChange={(v) => void apply([{ type: 'band', id: bm.id, props: { PrintOnFirstPage: String(v) } }], 'Page header')} />
              <Check label="On the last page" checked={bm.printOnLastPage} onChange={(v) => void apply([{ type: 'band', id: bm.id, props: { PrintOnLastPage: String(v) } }], 'Page header')} />
            </div>
          )}
        </Section>
      )}
      <Section title="Page">
        <Field label="Paper" wide>{(id) => <Select id={id} value={paper} options={[...Object.keys(PAPERS), 'Custom']} onChange={(k) => PAPERS[k] && page({ PageWidth: PAPERS[k][0], PageHeight: PAPERS[k][1] })} />}</Field>
        <div className="grid2">
          <Field label="Width">{(id) => <TextInput id={id} value={p.width.raw} step={step} onCommit={(v) => page({ PageWidth: v })} />}</Field>
          <Field label="Height">{(id) => <TextInput id={id} value={p.height.raw} step={step} onCommit={(v) => page({ PageHeight: v })} />}</Field>
          <Field label="Left margin">{(id) => <TextInput id={id} value={p.left.raw} step={step} onCommit={(v) => page({ LeftMargin: v })} />}</Field>
          <Field label="Right margin">{(id) => <TextInput id={id} value={p.right.raw} step={step} onCommit={(v) => page({ RightMargin: v })} />}</Field>
          <Field label="Top margin">{(id) => <TextInput id={id} value={p.top.raw} step={step} onCommit={(v) => page({ TopMargin: v })} />}</Field>
          <Field label="Bottom margin">{(id) => <TextInput id={id} value={p.bottom.raw} step={step} onCommit={(v) => page({ BottomMargin: v })} />}</Field>
          <Field label="Body width">{(id) => <TextInput id={id} value={model.bodyWidth.raw} step={step} onCommit={(v) => page({ BodyWidth: v })} />}</Field>
          <Field label="Language">{(id) => <ExprInput id={id} value={model.language ?? ''} placeholder="server" onCommit={(v) => void apply([{ type: 'report', props: { Language: v || null } }], 'Language')} onExpr={() => openExpression('Language', model.language ?? '', (v) => void apply([{ type: 'report', props: { Language: v || null } }], 'Language'))} />}</Field>
        </div>
        <div className="row wrap">
          {(['header', 'footer'] as const).map((b) => {
            const on = model.bands.some((x) => x.id === b);
            const filled = model.bands.find((x) => x.id === b)?.items.length ?? 0;
            return <Check key={b} label={`Page ${b}`} checked={on} onChange={(v) => void apply([{ type: 'toggleBand', id: b, enabled: v }], v ? `Add page ${b}` : `Remove page ${b}${filled ? ` and its ${filled} items` : ''}`)} />;
          })}
        </div>
      </Section>
      <Section title="Report">
        <button type="button" className="btn small" onClick={() => set({ dialog: { kind: 'code' } })}>VB code{model.code ? ` (${model.code.trim().split('\n').length} lines)` : ''}</button>
        <p className="hint">Select an item to edit it. Double-click a text to type in place; drag fields from the Data tab.</p>
      </Section>
    </>
  );
}

function parsePx(raw: string): number {
  const m = raw.match(/^([\d.]+)(cm|in)$/);
  return m ? Number(m[1]) * (m[2] === 'in' ? 96 : 96 / 2.54) : 0;
}
