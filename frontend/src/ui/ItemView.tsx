import { memo, useEffect, useState } from 'react';
import type { CSSProperties } from 'react';
import { host } from '../host';
import type { ImageModel, ItemModel, ReportModel, Style } from '../host';
import { offsets } from '../state/layout';
import type { Layout, Node } from '../state/layout';
import { useStore } from '../state/store';
import type { Drag } from '../state/store';
import type { Values } from '../state/values';

export interface Paint {
  model: ReportModel;
  layout: Layout;
  values: Values;
  /** Evaluated sample values, or the expressions themselves. */
  showValues: boolean;
}

const px = (v: string | undefined) => {
  const m = v?.match(/^(-?[\d.]+)(pt|px|cm|mm|in|pc)?$/);
  if (!m) return undefined;
  const n = Number(m[1]);
  const f = { pt: 96 / 72, cm: 96 / 2.54, mm: 96 / 25.4, in: 96, pc: 16, px: 1 }[m[2] ?? 'pt'] ?? 1;
  return n * f;
};

const color = (v: string | undefined) => (!v || v.startsWith('=') ? undefined : v);

/** Borders are drawn inside the box (inset), like the engine's, so neighbours share edges without shifting content. */
function borders(node: Node, v: Values, s: Style): CSSProperties {
  const out: string[] = [];
  const side = (name: string) => {
    const get = (k: string) => v.style(node, k, s[`${name}.${k}`] ?? s[`Border.${k}`]);
    const style = get('Style');
    if (!style || /^(none|default)$/i.test(style)) return null;
    return { style: style.toLowerCase(), width: Math.max(0.75, px(get('Width') ?? '1pt') ?? 1.33), color: color(get('Color')) ?? '#000' };
  };
  const css: CSSProperties = {};
  for (const [name, prop] of [['TopBorder', 'borderTop'], ['BottomBorder', 'borderBottom'], ['LeftBorder', 'borderLeft'], ['RightBorder', 'borderRight']] as const) {
    const b = side(name);
    if (!b) continue;
    const line = b.style === 'dashed' || b.style === 'dotted' || b.style === 'double' ? b.style : 'solid';
    css[prop] = `${b.width}px ${line} ${b.color}`;
    out.push(prop);
  }
  return css;
}

const flex: Record<string, string> = { top: 'flex-start', middle: 'center', bottom: 'flex-end' };

function runCss(node: Node, v: Values, box: Style, run: Style): CSSProperties {
  const get = (k: string) => v.style(node, k, run[k] ?? box[k]);
  const weight = get('FontWeight')?.toLowerCase();
  const deco = get('TextDecoration')?.toLowerCase();
  return {
    fontFamily: `"${(get('FontFamily') ?? 'Arial').replaceAll('"', '')}", Arial, sans-serif`,
    fontSize: px(get('FontSize') ?? '10pt'),
    fontWeight: !weight || weight === 'normal' ? 400 : weight === 'bold' ? 700 : ({ thin: 100, extralight: 200, light: 300, medium: 500, semibold: 600, extrabold: 800, heavy: 900 } as Record<string, number>)[weight] ?? (Number(weight) || 400),
    fontStyle: get('FontStyle')?.toLowerCase() === 'italic' ? 'italic' : undefined,
    textDecoration: deco === 'underline' ? 'underline' : deco === 'linethrough' ? 'line-through' : deco === 'overline' ? 'overline' : undefined,
    color: color(get('Color')) ?? '#000',
  };
}

const imageCache = new Map<string, string>();

function EmbeddedImage({ image, sizing }: { image: ImageModel; sizing?: string }) {
  const [src, setSrc] = useState(imageCache.get(image.hash));
  useEffect(() => {
    const cached = imageCache.get(image.hash);
    if (cached) return setSrc(cached);
    let live = true;
    void host.image(image.name).then((r) => {
      if (!r) return;
      const url = `data:${r.mimeType};base64,${r.data.replace(/\s+/g, '')}`;
      imageCache.set(image.hash, url);
      if (live) setSrc(url);
    }).catch(() => undefined);
    return () => void (live = false);
  }, [image]);
  return src ? <img src={src} alt="" draggable={false} style={fit(sizing)} /> : null;
}

const fit = (sizing?: string): CSSProperties =>
  sizing === 'Fit' ? { width: '100%', height: '100%' }
  : sizing === 'Clip' || sizing === 'AutoSize' ? { objectFit: 'none', objectPosition: 'left top', width: '100%', height: '100%' }
  : { width: '100%', height: '100%', objectFit: 'contain', objectPosition: 'left top' };

interface Props { node: Node; paint: Paint; left: number; top: number }

export const ItemView = memo(function ItemView({ node, paint, left, top }: Props) {
  const { item } = node;
  const { values } = paint;
  const hidden = values.hidden(node);
  const s = item.style;
  const base: CSSProperties = {
    left,
    top,
    width: node.box.w,
    height: node.box.h,
    zIndex: item.inCell ? undefined : item.zIndex || undefined,
    backgroundColor: color(values.style(node, 'BackgroundColor', s.BackgroundColor)),
  };
  const cls = `item ${item.type.toLowerCase()}${hidden ? ' is-hidden' : ''}`;

  switch (item.type) {
    case 'Textbox':
      return <TextboxView node={node} paint={paint} style={{ ...base, ...borders(node, values, s) }} cls={cls} />;
    case 'Line':
      return <LineView node={node} paint={paint} style={base} cls={cls} />;
    case 'Image':
      return (
        <div className={cls} data-id={item.id} style={{ ...base, ...borders(node, values, s) }}>
          <ImageContent item={item} node={node} paint={paint} />
        </div>
      );
    case 'Rectangle':
      return (
        <div className={cls} data-id={item.id} style={{ ...base, ...borders(node, values, s) }}>
          <Children items={item.children ?? []} paint={paint} border={node} />
        </div>
      );
    case 'Tablix':
      return <TablixView node={node} paint={paint} style={{ ...base, ...borders(node, values, s) }} cls={cls} />;
    default:
      return (
        <div className={cls + ' unsupported'} data-id={item.id} style={base}>
          {item.type}: {item.name}
        </div>
      );
  }
});

/** Children are positioned from the outer edge; borders of the parent must not shift them. */
function Children({ items, paint, border }: { items: ItemModel[]; paint: Paint; border: Node }) {
  const drag = useStore((s) => s.drag);
  return (
    <div className="children">
      {items.map((c) => {
        const n = paint.layout.nodes.get(c.id);
        return n && <Placed key={c.id} node={n} paint={paint} origin={border.box} drag={drag} />;
      })}
    </div>
  );
}

/** An item at its place, or where the current drag puts it. */
export function Placed({ node, paint, origin, drag }: { node: Node; paint: Paint; origin: { x: number; y: number }; drag: Drag | null }) {
  const d = drag?.boxes[node.id];
  if (!d) return <ItemView node={node} paint={paint} left={node.box.x - origin.x} top={node.box.y - origin.y} />;
  const resized = (d.w !== node.box.w || d.h !== node.box.h) && node.item.type !== 'Tablix';
  return <ItemView node={resized ? { ...node, box: { ...node.box, w: d.w, h: d.h } } : node} paint={paint} left={d.x - origin.x} top={d.y - origin.y} />;
}

function ImageContent({ item, node, paint }: { item: ItemModel; node: Node; paint: Paint }) {
  const v = item.value ?? '';
  if (item.source === 'Embedded') {
    const name = v.startsWith('=') ? paint.values.raw(node, v).text : v;
    const img = paint.model.images.find((i) => i.name === name);
    return img ? <EmbeddedImage image={img} sizing={item.sizing} /> : <span className="placeholder">{name || 'No image'}</span>;
  }
  if (item.source === 'Database' && paint.showValues) {
    const r = paint.values.raw(node, v);
    const data = typeof r.value === 'string' ? r.value : undefined;
    if (data && data.length > 40) return <img src={`data:${item.mimeType ?? 'image/png'};base64,${data}`} alt="" draggable={false} style={fit(item.sizing)} />;
  }
  return <span className="placeholder">{v.replace(/^=/, '') || 'No image'}</span>;
}

function LineView({ node, paint, style, cls }: { node: Node; paint: Paint; style: CSSProperties; cls: string }) {
  const { item } = node;
  const get = (k: string) => paint.values.style(node, k, item.style['Border.' + k]);
  const w = Math.max(0.75, px(get('Width') ?? '1pt') ?? 1.33);
  const dash = get('Style')?.toLowerCase();
  return (
    <div className={cls} data-id={item.id} style={style}>
      <svg width={Math.max(1, node.box.w)} height={Math.max(1, node.box.h)}>
        <line x1={0} y1={0} x2={node.box.w} y2={node.box.h} stroke={color(get('Color')) ?? '#000'} strokeWidth={w} strokeDasharray={dash === 'dashed' ? `${w * 3} ${w * 2}` : dash === 'dotted' ? `${w} ${w}` : undefined} />
      </svg>
      <span className="line-hit" />
    </div>
  );
}

function TextboxView({ node, paint, style, cls }: { node: Node; paint: Paint; style: CSSProperties; cls: string }) {
  const { item } = node;
  const { values, showValues } = paint;
  const s = item.style;
  const pad = (k: string) => px(values.style(node, k, s[k])) ?? 0;
  const writing = values.style(node, 'WritingMode', s.WritingMode);
  const first = item.paragraphs?.[0]?.runs[0];
  const align = (v: string | undefined) => {
    const a = v?.toLowerCase();
    return a === 'left' || a === 'center' || a === 'right' ? a : undefined;
  };
  return (
    <div
      className={item.canGrow || node.box.h < 15 ? cls + ' grows' : cls}
      data-id={item.id}
      style={{
        ...style,
        padding: `${pad('PaddingTop')}px ${pad('PaddingRight')}px ${pad('PaddingBottom')}px ${pad('PaddingLeft')}px`,
        justifyContent: flex[(values.style(node, 'VerticalAlign', s.VerticalAlign) ?? 'top').toLowerCase()] ?? 'flex-start',
        writingMode: writing === 'Vertical' ? 'vertical-rl' : writing === 'Rotate270' ? 'sideways-lr' : undefined,
        direction: s.Direction === 'RTL' ? 'rtl' : undefined,
      }}
    >
      {item.paragraphs?.map((p, pi) => {
        const texts = p.runs.map((r, ri) => (showValues ? values.text(node, pi, ri, r) : { text: r.value }));
        const numeric = showValues && p.runs.length === 1 && /^[=]/.test(p.runs[0].value.trimStart()) && !align(p.style.TextAlign ?? s.TextAlign) && /^-?[\d\s .,]+$/.test(texts[0].text) && texts[0].text.trim() !== '';
        const textAlign = align(values.style(node, 'TextAlign', p.style.TextAlign ?? s.TextAlign)) ?? (numeric && isNumberField(paint, p.runs[0].value) ? 'right' : 'left');
        return (
          <div key={pi} className="para" style={{ textAlign, lineHeight: p.style.LineHeight ? `${px(p.style.LineHeight)}px` : undefined, paddingLeft: px(p.style.LeftIndent), paddingRight: px(p.style.RightIndent), marginTop: px(p.style.SpaceBefore), marginBottom: px(p.style.SpaceAfter) }}>
            {p.runs.map((r, ri) => {
              const t = texts[ri];
              const css = runCss(node, values, s, r.style);
              const isExpr = r.value.trimStart().startsWith('=');
              if (!showValues && isExpr) return <span key={ri} className="expr" style={{ color: css.color, fontSize: Math.min(11, Number(css.fontSize) || 11) }}>{shorten(r.value)}</span>;
              return <span key={ri} style={css} className={t.error ? 'eval-error' : undefined}>{t.text}</span>;
            })}
            {p.runs.every((_, ri) => texts[ri].text === '') && <span style={first ? runCss(node, values, s, first.style) : undefined}>{'​'}</span>}
          </div>
        );
      })}
    </div>
  );
}

const isNumberField = (paint: Paint, src: string) => {
  const f = src.match(/Fields!(\w+)\.Value/)?.[1];
  const t = f && paint.model.dataSets.flatMap((d) => d.fields).find((x) => x.name === f)?.type;
  return t === 'Decimal' || t === 'Int32' || t === 'Int64' || t === 'Double';
};

/** =First(Fields!No.Value, "DS") → [First(No)], as designers show it. */
function shorten(v: string): string {
  const s = v.trim();
  const m = s.match(/^=\s*(?:(First|Last|Sum|Max|Min|Count|Avg)\s*\(\s*)?Fields!(\w+)\.Value(?:\s*,\s*"[^"]*")?\s*\)?$/i);
  if (m) return m[1] ? `[${m[1]}(${m[2]})]` : `[${m[2]}]`;
  const p = s.match(/^=\s*Parameters!(\w+)\.Value$/i);
  return p ? `[@${p[1]}]` : s;
}

function TablixView({ node, paint, style, cls }: { node: Node; paint: Paint; style: CSSProperties; cls: string }) {
  const { item } = node;
  const t = item.tablix!;
  const xs = offsets(t.columns.map((c) => c.px), t.bodyX);
  const ys = offsets(t.rows.map((r) => r.height.px), t.bodyY);
  return (
    <div className={cls} data-id={item.id} style={style}>
      <div className="children">
        {t.headerCells.map((h) => {
          const n = h.item && paint.layout.nodes.get(h.item.id);
          return n ? <ItemView key={h.id} node={n} paint={paint} left={h.x} top={h.y} /> : <div key={h.id} className="cell-empty" style={{ left: h.x, top: h.y, width: h.w, height: h.h }} />;
        })}
        {t.rows.map((r, ri) =>
          r.cells.map((c) => {
            const id = `${item.id}@${ri},${c.col}`;
            const w = xs[c.col + c.colSpan] - xs[c.col];
            const n = c.item && paint.layout.nodes.get(c.item.id);
            // A nested table or a rectangle may be smaller or larger than its cell; the cell itself stays clickable.
            if (!n) return <div key={id} className="cell-empty" data-cell={id} style={{ left: xs[c.col], top: ys[ri], width: w, height: r.height.px }} />;
            return <ItemView key={id} node={n} paint={paint} left={xs[c.col]} top={ys[ri]} />;
          }),
        )}
      </div>
    </div>
  );
}
