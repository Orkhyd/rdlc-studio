import { useEffect, useRef, useState } from 'react';
import { AlertTriangle, CircleAlert, FileDown, RefreshCw, ZoomIn, ZoomOut } from 'lucide-react';
import * as pdfjs from 'pdfjs-dist';
import type { PDFDocumentProxy, PDFPageProxy } from 'pdfjs-dist';
import PdfWorker from 'pdfjs-dist/build/pdf.worker.min.mjs?worker&inline';
import { host } from '../host';
import type { RenderMessage } from '../host';
import { itemOf, requestRender, select, selectParent } from '../state/actions';
import { fail, set, useStore } from '../state/store';
import { IconButton } from './controls';

pdfjs.GlobalWorkerOptions.workerPort = new PdfWorker();

const ITEM_LINK = 'http://rdlc.item/';

interface Spot { id: string; left: number; top: number; width: number; height: number }

/** Keeps the last good document on screen while the next one is prepared, so the preview never flashes or jumps. */
export function Preview() {
  const render = useStore((s) => s.render);
  const rendering = useStore((s) => s.rendering);
  const stale = useStore((s) => s.renderStale);
  const zoomPref = useStore((s) => s.previewZoom);
  const [doc, setDoc] = useState<PDFDocumentProxy | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const [width, setWidth] = useState(0);
  const [showMessages, setShowMessages] = useState(false);
  const scroller = useRef<HTMLDivElement>(null);

  useEffect(() => {
    const el = scroller.current;
    if (!el) return;
    const ro = new ResizeObserver(() => setWidth(el.clientWidth));
    ro.observe(el);
    return () => ro.disconnect();
  }, []);

  useEffect(() => {
    if (!render?.ok || !render.files[0]) return;
    let live = true;
    const bytes = Uint8Array.from(atob(render.files[0]), (c) => c.charCodeAt(0));
    const task = pdfjs.getDocument({ data: bytes });
    task.promise.then(
      (d) => {
        if (!live) return void d.loadingTask.destroy();
        setProblem(null);
        setDoc((old) => {
          // The old one is still being shown until the pages of the new one are drawn.
          if (old) setTimeout(() => void old.loadingTask.destroy(), 4000);
          return d;
        });
      },
      (e: Error) => live && setProblem(e.message),
    );
    return () => void (live = false);
  }, [render]);

  const [pages, setPages] = useState<PDFPageProxy[]>([]);
  useEffect(() => {
    if (!doc) return;
    let live = true;
    void Promise.all(Array.from({ length: Math.min(doc.numPages, 60) }, (_, i) => doc.getPage(i + 1))).then((p) => live && setPages(p)).catch(() => undefined);
    return () => void (live = false);
  }, [doc]);

  const pageWidth = pages[0]?.getViewport({ scale: 96 / 72 }).width ?? 794;
  // Rounded down: a page a fraction too wide would bring a scrollbar that narrows the pane and changes the fit again.
  const scale = zoomPref === 'fit' ? Math.max(0.2, Math.floor(Math.min(2, (width - 41) / pageWidth) * 1000) / 1000) : zoomPref;
  const zoom = (f: number) => set({ previewZoom: Math.min(4, Math.max(0.2, Math.round(scale * f * 100) / 100)) });

  useEffect(() => {
    const el = scroller.current;
    if (!el) return;
    const onWheel = (e: WheelEvent) => {
      if (!e.ctrlKey && !e.metaKey) return;
      e.preventDefault();
      set({ previewZoom: Math.min(4, Math.max(0.2, Math.round(scale * Math.exp(-e.deltaY * 0.0015) * 100) / 100)) });
    };
    el.addEventListener('wheel', onWheel, { passive: false });
    return () => el.removeEventListener('wheel', onWheel);
  }, [scale]);

  const errors = render && !render.ok ? render.errors : [];
  const warnings = render?.warnings ?? [];

  return (
    <div className="preview">
      <div className="pane-bar">
        <span className={`dot ${rendering || stale ? 'busy' : errors.length ? 'bad' : 'good'}`} />
        <span className="muted" aria-live="polite">
          {rendering ? 'Rendering…' : errors.length ? 'Does not render' : doc ? `${doc.numPages} page${doc.numPages > 1 ? 's' : ''}, ${((render?.durationMs ?? 0) / 1000).toFixed(1)} s` : 'Preview'}
        </span>
        <span className="grow" />
        {warnings.length > 0 && <IconButton icon={<AlertTriangle size={14} />} label={String(warnings.length)} title="Engine warnings" active={showMessages} onClick={() => setShowMessages(!showMessages)} />}
        <IconButton icon={<ZoomOut size={15} />} title="Zoom out" onClick={() => zoom(1 / 1.15)} />
        <button type="button" className="zoom" title="Fit to width" onClick={() => set({ previewZoom: 'fit' })}>{Math.round(scale * 100)}%</button>
        <IconButton icon={<ZoomIn size={15} />} title="Zoom in" onClick={() => zoom(1.15)} />
        <IconButton icon={<RefreshCw size={14} className={rendering ? 'spin' : undefined} />} title="Render again" onClick={() => requestRender(0)} />
        <ExportMenu />
      </div>
      {errors.length > 0 && <Messages list={errors} kind="error" title="The report engine refuses this layout" />}
      {showMessages && warnings.length > 0 && <Messages list={warnings} kind="warning" title="Warnings" />}
      {problem && <div className="messages error">The PDF cannot be displayed: {problem}</div>}
      <div className={`preview-pages${errors.length ? ' outdated' : ''}`} ref={scroller}>
        {pages.map((p, i) => <Page key={i} page={p} scale={scale} index={i} />)}
        {!doc && !errors.length && <p className="empty">{rendering ? 'First render: the engine is warming up.' : 'Nothing rendered yet.'}</p>}
      </div>
    </div>
  );
}

function ExportMenu() {
  const [open, setOpen] = useState(false);
  const root = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (!open) return;
    const close = (e: globalThis.PointerEvent) => !root.current?.contains(e.target as Node) && setOpen(false);
    window.addEventListener('pointerdown', close, true);
    return () => window.removeEventListener('pointerdown', close, true);
  }, [open]);
  const go = (f: 'pdf' | 'docx' | 'xlsx' | 'png') => {
    setOpen(false);
    host.exportFile(f).catch(fail);
  };
  return (
    <div className="dropdown" ref={root}>
      <IconButton icon={<FileDown size={15} />} title="Export" active={open} onClick={() => setOpen(!open)} />
      {open && (
        <div className="popover menu right">
          <button type="button" onClick={() => go('pdf')}>PDF</button>
          <button type="button" onClick={() => go('docx')}>Word</button>
          <button type="button" onClick={() => go('xlsx')}>Excel</button>
          <button type="button" onClick={() => go('png')}>Images (PNG)</button>
        </div>
      )}
    </div>
  );
}

function Messages({ list, kind, title }: { list: RenderMessage[]; kind: 'error' | 'warning'; title: string }) {
  return (
    <div className={`messages ${kind}`} role={kind === 'error' ? 'alert' : undefined}>
      <strong>{kind === 'error' ? <CircleAlert size={14} /> : <AlertTriangle size={14} />}{title}</strong>
      <ul>
        {list.slice(0, 30).map((m, i) => (
          <li key={i}>
            {m.itemId && itemOf(m.itemId) && <button type="button" className="link" onClick={() => select([m.itemId!], true)}>{m.itemId}</button>}
            <span>{m.message}</span>
          </li>
        ))}
      </ul>
    </div>
  );
}

function Page({ page, scale, index }: { page: PDFPageProxy; scale: number; index: number }) {
  const holder = useRef<HTMLDivElement>(null);
  const [spots, setSpots] = useState<Spot[]>([]);
  const selection = useStore((s) => s.selection);
  const [hover, setHover] = useState<string | null>(null);
  const viewport = page.getViewport({ scale: scale * (96 / 72) });

  useEffect(() => {
    let live = true;
    const v = page.getViewport({ scale: scale * (96 / 72) });
    const dpr = Math.min(window.devicePixelRatio || 1, 2.5);
    const canvas = document.createElement('canvas');
    canvas.width = Math.floor(v.width * dpr);
    canvas.height = Math.floor(v.height * dpr);
    const task = page.render({ canvas, viewport: v, transform: dpr === 1 ? undefined : [dpr, 0, 0, dpr, 0, 0], annotationMode: pdfjs.AnnotationMode.DISABLE });
    task.promise.then(
      () => {
        if (!live || !holder.current) return;
        holder.current.replaceChildren(canvas);
      },
      () => undefined, // cancelled by a newer render
    );
    void page.getAnnotations().then((list) => {
      if (!live) return;
      const out: Spot[] = [];
      for (const a of list as { subtype?: string; url?: string; unsafeUrl?: string; rect: number[] }[]) {
        const url = a.unsafeUrl ?? a.url ?? '';
        if (a.subtype !== 'Link' || !url.startsWith(ITEM_LINK)) continue;
        const [x1, y1] = v.convertToViewportPoint(a.rect[0], a.rect[1]);
        const [x2, y2] = v.convertToViewportPoint(a.rect[2], a.rect[3]);
        out.push({ id: decodeURIComponent(url.slice(ITEM_LINK.length)).replace(/\/$/, ''), left: Math.min(x1, x2), top: Math.min(y1, y2), width: Math.abs(x2 - x1), height: Math.abs(y2 - y1) });
      }
      setSpots(out);
    }).catch(() => undefined);
    return () => {
      live = false;
      task.cancel();
    };
  }, [page, scale]);

  return (
    <div className="pdf-page" style={{ width: viewport.width, height: viewport.height }} aria-label={`Page ${index + 1}`}>
      <div ref={holder} className="pdf-canvas" />
      <div
        className="spots"
        onPointerMove={(e) => setHover((e.target as HTMLElement).dataset.spot ?? null)}
        onPointerLeave={() => setHover(null)}
        onClick={(e) => {
          const id = (e.target as HTMLElement).dataset.spot;
          if (!id) return select([]);
          // Clicking the selected item again widens to its container.
          if (selection.length === 1 && selection[0] === id) selectParent();
          else select([id], true);
        }}
      >
        {spots.map((s, i) => (
          <div key={i} data-spot={s.id} title={s.id} className={`spot${selection.includes(s.id) ? ' on' : ''}${hover === s.id ? ' hover' : ''}`} style={{ left: s.left, top: s.top, width: s.width, height: s.height }} />
        ))}
      </div>
    </div>
  );
}
