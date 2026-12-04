import { useEffect, useId, useRef, useState } from 'react';
import type { ReactNode } from 'react';
import { FunctionSquare } from 'lucide-react';

export function IconButton({ icon, title, onClick, active, disabled, label }: { icon: ReactNode; title: string; onClick: () => void; active?: boolean; disabled?: boolean; label?: string }) {
  return (
    <button type="button" className={`icon-btn${active ? ' on' : ''}${label ? ' with-label' : ''}`} title={title} aria-label={title} aria-pressed={active} disabled={disabled} onClick={onClick}>
      {icon}
      {label && <span>{label}</span>}
    </button>
  );
}

export function Section({ title, children, open = true, extra }: { title: string; children: ReactNode; open?: boolean; extra?: ReactNode }) {
  const key = 'rdlc-section-' + title;
  const [isOpen, setOpen] = useState(() => {
    try {
      return (localStorage.getItem(key) ?? (open ? '1' : '0')) === '1';
    } catch {
      return open;
    }
  });
  const toggle = () => {
    setOpen(!isOpen);
    try {
      localStorage.setItem(key, isOpen ? '0' : '1');
    } catch {
      // only a convenience
    }
  };
  return (
    <section className={`section${isOpen ? '' : ' closed'}`}>
      <header>
        <button type="button" onClick={toggle} aria-expanded={isOpen}>
          <i className="chev" />
          {title}
        </button>
        {extra}
      </header>
      {isOpen && <div className="section-body">{children}</div>}
    </section>
  );
}

export function Field({ label, children, wide }: { label: string; children: (id: string) => ReactNode; wide?: boolean }) {
  const id = useId();
  return (
    <div className={`field${wide ? ' wide' : ''}`}>
      <label htmlFor={id}>{label}</label>
      {children(id)}
    </div>
  );
}

/** Text that is committed on Enter or when focus leaves, and reverted on Escape. `mixed` stands for several different values. */
export function TextInput({ id, value, onCommit, placeholder, mixed, list, disabled, mono, step }: {
  id?: string; value: string; onCommit: (v: string) => void; placeholder?: string; mixed?: boolean; list?: string; disabled?: boolean; mono?: boolean;
  /** Arrow keys change a number with a unit by this much. */
  step?: number;
}) {
  const [draft, setDraft] = useState(value);
  const focused = useRef(false);
  const cancelled = useRef(false);
  useEffect(() => {
    if (!focused.current) setDraft(value);
  }, [value]);
  const commit = (v: string) => {
    if (v !== value) onCommit(v);
  };
  return (
    <input
      id={id}
      value={draft}
      list={list}
      disabled={disabled}
      spellCheck={false}
      className={mono ? 'mono' : undefined}
      placeholder={mixed ? 'mixed' : placeholder}
      onFocus={(e) => {
        focused.current = true;
        cancelled.current = false;
        e.target.select();
      }}
      onBlur={() => {
        focused.current = false;
        if (cancelled.current) setDraft(value);
        else commit(draft);
      }}
      onChange={(e) => {
        setDraft(e.target.value);
        // Picking from the suggestion list commits at once.
        if (list && !(e.nativeEvent as InputEvent).inputType) commit(e.target.value);
      }}
      onKeyDown={(e) => {
        e.stopPropagation();
        if (e.key === 'Enter') {
          commit(draft);
          e.currentTarget.select();
        } else if (e.key === 'Escape') {
          cancelled.current = true;
          setDraft(value);
          e.currentTarget.blur();
        } else if (step && (e.key === 'ArrowUp' || e.key === 'ArrowDown')) {
          const m = draft.replace(',', '.').match(/^\s*(-?[\d.]+)\s*(\w*)\s*$/);
          if (!m) return;
          e.preventDefault();
          const by = step * (e.shiftKey ? 10 : 1) * (e.key === 'ArrowUp' ? 1 : -1);
          const v = Math.round((Number(m[1]) + by) * 1000) / 1000 + m[2];
          setDraft(v);
          commit(v);
        }
      }}
    />
  );
}

export function Select({ id, value, options, onChange, mixed }: { id?: string; value: string; options: (string | { value: string; label: string })[]; onChange: (v: string) => void; mixed?: boolean }) {
  const opts = options.map((o) => (typeof o === 'string' ? { value: o, label: o } : o));
  const known = opts.some((o) => o.value === value);
  return (
    <select id={id} value={mixed ? '\u0000' : value} onChange={(e) => onChange(e.target.value)}>
      {mixed && <option value={'\u0000'} disabled>mixed</option>}
      {!mixed && !known && <option value={value}>{value || ' '}</option>}
      {opts.map((o) => <option key={o.value} value={o.value}>{o.label}</option>)}
    </select>
  );
}

export function Check({ label, checked, onChange, mixed }: { label: string; checked: boolean; onChange: (v: boolean) => void; mixed?: boolean }) {
  const ref = useRef<HTMLInputElement>(null);
  useEffect(() => {
    if (ref.current) ref.current.indeterminate = !!mixed;
  }, [mixed]);
  return (
    <label className="check">
      <input ref={ref} type="checkbox" checked={checked} onChange={(e) => onChange(e.target.checked)} />
      {label}
    </label>
  );
}

/** A value that may also be an expression. */
export function ExprInput({ id, value, onCommit, onExpr, placeholder, mixed, list, step }: { id?: string; value: string; onCommit: (v: string) => void; onExpr: () => void; placeholder?: string; mixed?: boolean; list?: string; step?: number }) {
  const isExpr = value.trimStart().startsWith('=');
  return (
    <div className={`with-fx${isExpr ? ' is-expr' : ''}`}>
      <TextInput id={id} value={value} onCommit={onCommit} placeholder={placeholder} mixed={mixed} list={list} mono={isExpr} step={step} />
      <button type="button" className="fx" title="Edit as expression" onClick={onExpr}><FunctionSquare size={13} /></button>
    </div>
  );
}

const NAMED: Record<string, string> = {};
/** Any CSS colour name to #rrggbb, for the native picker. */
function toHex(c: string): string {
  if (/^#[0-9a-f]{6}$/i.test(c)) return c;
  if (NAMED[c]) return NAMED[c];
  const ctx = document.createElement('canvas').getContext('2d');
  if (!ctx) return '#000000';
  ctx.fillStyle = '#000000';
  ctx.fillStyle = c;
  const v = String(ctx.fillStyle);
  return (NAMED[c] = v.startsWith('#') ? v : '#000000');
}

export function ColorInput({ id, value, onCommit, onExpr, mixed, swatches, none = 'none' }: { id?: string; value: string; onCommit: (v: string | null) => void; onExpr: () => void; mixed?: boolean; swatches: string[]; none?: string }) {
  const [open, setOpen] = useState(false);
  const root = useRef<HTMLDivElement>(null);
  const isExpr = value.trimStart().startsWith('=');
  useEffect(() => {
    if (!open) return;
    const close = (e: globalThis.PointerEvent) => !root.current?.contains(e.target as globalThis.Node) && setOpen(false);
    window.addEventListener('pointerdown', close, true);
    return () => window.removeEventListener('pointerdown', close, true);
  }, [open]);
  return (
    <div className={`with-fx color${isExpr ? ' is-expr' : ''}`} ref={root}>
      <button type="button" className={`swatch${!value || isExpr ? ' empty' : ''}`} style={{ backgroundColor: value && !isExpr ? value : undefined }} title="Pick a colour" onClick={() => setOpen(!open)} />
      <TextInput id={id} value={value} onCommit={(v) => onCommit(v.trim() || null)} placeholder={none} mixed={mixed} mono={isExpr} />
      <button type="button" className="fx" title="Edit as expression" onClick={onExpr}><FunctionSquare size={13} /></button>
      {open && (
        <div className="popover swatches">
          {swatches.length > 0 && <p>Used in this report</p>}
          <div className="grid">
            {swatches.map((c) => <button key={c} type="button" className="swatch" style={{ backgroundColor: c }} title={c} onClick={() => { onCommit(c); setOpen(false); }} />)}
          </div>
          <div className="row">
            <input type="color" value={value && !isExpr ? toHex(value) : '#000000'} onChange={(e) => onCommit(e.target.value)} aria-label="Custom colour" />
            <button type="button" className="btn small" onClick={() => { onCommit(null); setOpen(false); }}>Clear</button>
          </div>
        </div>
      )}
    </div>
  );
}

export function Modal({ title, children, onClose, width = 720, footer }: { title: string; children: ReactNode; onClose: () => void; width?: number; footer?: ReactNode }) {
  const ref = useRef<HTMLDivElement>(null);
  const restore = useRef<Element | null>(document.activeElement);
  const close = useRef(onClose);
  close.current = onClose;
  useEffect(() => {
    const el = ref.current;
    if (el && !el.contains(document.activeElement)) el.querySelector<HTMLElement>('[autofocus], textarea, input, button')?.focus();
    const back = restore.current;
    // Focus can end up outside the dialog (VS Code refocuses its webview after a click): Escape still closes it.
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape' && !e.defaultPrevented && !ref.current?.contains(e.target as Node)) {
        e.preventDefault();
        close.current();
      }
    };
    window.addEventListener('keydown', onKey);
    return () => {
      window.removeEventListener('keydown', onKey);
      (back as HTMLElement | null)?.focus?.();
    };
  }, []);
  return (
    <div className="modal-back" onPointerDown={(e) => e.target === e.currentTarget && onClose()}>
      <div
        className="modal"
        role="dialog"
        aria-modal="true"
        aria-label={title}
        ref={ref}
        style={{ width }}
        onKeyDown={(e) => {
          if (e.key === 'Escape') {
            e.stopPropagation();
            onClose();
          }
          if (e.key !== 'Tab') return;
          const f = [...(ref.current?.querySelectorAll<HTMLElement>('button:not(:disabled), input, select, textarea, [tabindex="0"]') ?? [])].filter((x) => x.offsetParent);
          if (f.length === 0) return;
          const i = f.indexOf(document.activeElement as HTMLElement);
          if (e.shiftKey && i <= 0) { e.preventDefault(); f[f.length - 1].focus(); }
          else if (!e.shiftKey && i === f.length - 1) { e.preventDefault(); f[0].focus(); }
        }}
      >
        <header>
          <h2>{title}</h2>
          <button type="button" className="icon-btn" title="Close" aria-label="Close" onClick={onClose}>×</button>
        </header>
        <div className="modal-body">{children}</div>
        {footer && <footer>{footer}</footer>}
      </div>
    </div>
  );
}

/** Drag handle between two panels. */
export function Splitter({ onDrag, title }: { onDrag: (dx: number, start: boolean) => void; title: string }) {
  return (
    <div
      className="splitter"
      role="separator"
      title={title}
      onPointerDown={(e) => {
        e.preventDefault();
        const x = e.clientX;
        onDrag(0, true);
        document.body.classList.add('gesturing', 'col-resizing');
        const move = (m: globalThis.PointerEvent) => onDrag(m.clientX - x, false);
        const up = () => {
          document.body.classList.remove('gesturing', 'col-resizing');
          window.removeEventListener('pointermove', move);
          window.removeEventListener('pointerup', up);
        };
        window.addEventListener('pointermove', move);
        window.addEventListener('pointerup', up);
      }}
    />
  );
}
