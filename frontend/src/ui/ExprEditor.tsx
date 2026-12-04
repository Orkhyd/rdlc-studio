import { useEffect, useLayoutEffect, useMemo, useRef, useState } from 'react';
import { FUNCTION_DOCS, complete, createCodeHost, diagnose, tokenize } from '../expr/index.ts';
import type { Completion, ExprMeta } from '../expr/index.ts';
import type { ReportModel } from '../host';
import { flatMembers } from '../state/layout';
import { Modal } from './controls';
import { useTheValues } from './valuesContext';

export function useExprMeta(model: ReportModel | undefined): ExprMeta {
  const v = useTheValues();
  return useMemo(() => {
    const scopes = new Set<string>();
    const items: string[] = [];
    for (const n of v?.layout.list ?? []) {
      if (n.item.type === 'Textbox') items.push(n.item.name);
      if (n.item.tablix) {
        scopes.add(n.item.name);
        for (const { m } of flatMembers(n.item.tablix.rowMembers)) if (m.group) scopes.add(m.group);
        for (const { m } of flatMembers(n.item.tablix.columnMembers)) if (m.group) scopes.add(m.group);
      }
    }
    return {
      fields: (model?.dataSets ?? []).flatMap((d) => d.fields.map((f) => ({ name: f.name, type: f.type, dataset: d.name }))),
      parameters: (model?.parameters ?? []).map((p) => p.name),
      datasets: (model?.dataSets ?? []).map((d) => d.name),
      scopes: [...scopes],
      codeFunctions: createCodeHost(model?.code).functions,
      reportItems: items,
    };
  }, [model, v?.layout]);
}

type Pick = 'Fields' | 'Parameters' | 'Built-in' | 'Functions' | 'Code' | 'Items';

const GLOBALS: [string, string][] = [
  ['=Globals!PageNumber', 'Current page'], ['=Globals!TotalPages', 'Number of pages'], ['=Globals!ExecutionTime', 'When the report ran'], ['=Globals!ReportName', 'Name of the report'],
  ['=Globals!RenderFormat.Name', 'PDF, WORDOPENXML…'], ['=User!UserID', 'Who runs it'], ['=User!Language', 'Language of the user'],
];

export function ExprEditor({ title, value, onSave, onClose, itemId }: { title: string; value: string; onSave: (v: string) => void; onClose: () => void; itemId?: string }) {
  const v = useTheValues();
  const meta = useExprMeta(v?.model);
  const [text, setText] = useState(value);
  const [cursor, setCursor] = useState(value.length);
  const [active, setActive] = useState(0);
  const [menuOpen, setMenuOpen] = useState(false);
  const [pick, setPick] = useState<Pick>('Fields');
  const [q, setQ] = useState('');
  const area = useRef<HTMLTextAreaElement>(null);
  const back = useRef<HTMLPreElement>(null);
  const pending = useRef<number | null>(null);
  const isExpr = text.trimStart().startsWith('=');

  useEffect(() => {
    const el = area.current!;
    el.focus();
    el.setSelectionRange(value.length, value.length);
  }, [value]);

  useLayoutEffect(() => {
    if (pending.current === null) return;
    area.current?.setSelectionRange(pending.current, pending.current);
    setCursor(pending.current);
    pending.current = null;
  }, [text]);

  const tokens = useMemo(() => (isExpr ? tokenize(text) : []), [text, isExpr]);
  const problems = useMemo(() => (isExpr ? diagnose(text, meta) : []), [text, isExpr, meta]);
  const completion = useMemo(() => (menuOpen && isExpr ? complete(text, cursor, meta) : null), [menuOpen, isExpr, text, cursor, meta]);
  const options = completion?.items.slice(0, 60) ?? [];
  const node = itemId ? v?.layout.nodes.get(itemId) : undefined;
  const result = useMemo(() => {
    if (!isExpr || !v) return null;
    const n = node ?? v.layout.list[0];
    return n ? v.values.raw(n, text) : null;
  }, [text, isExpr, v, node]);

  const insert = (c: Completion) => {
    if (!completion) return;
    const next = text.slice(0, completion.from) + c.insert + text.slice(completion.to);
    pending.current = completion.from + (c.cursorOffset ?? c.insert.length);
    setText(next);
    setMenuOpen(/!$/.test(c.insert));
    setActive(0);
  };

  const insertText = (s: string) => {
    const el = area.current!;
    const at = el.selectionStart;
    let body = s;
    let base = text;
    if (!isExpr) {
      if (text.trim() === '') base = '=';
      else base = '="' + text.replaceAll('"', '""') + '" & ';
    }
    const pos = isExpr ? at : base.length;
    body = body.replace(/^=/, '');
    const next = base.slice(0, pos) + body + base.slice(isExpr ? el.selectionEnd : pos);
    pending.current = pos + (body.includes('()') ? body.indexOf('()') + 1 : body.length);
    setText(next);
    el.focus();
  };

  const list = useMemo(() => {
    const f = q.toLowerCase();
    const has = (s: string) => !f || s.toLowerCase().includes(f);
    switch (pick) {
      case 'Fields': return meta.fields.filter((x) => has(x.name)).map((x) => ({ key: x.dataset + x.name, label: x.name, detail: x.type ?? '', insert: `Fields!${x.name}.Value` }));
      case 'Parameters': return meta.parameters.filter(has).map((x) => ({ key: x, label: x, detail: '', insert: `Parameters!${x}.Value` }));
      case 'Built-in': return GLOBALS.filter(([e, d]) => has(e + d)).map(([e, d]) => ({ key: e, label: e.slice(1), detail: d, insert: e }));
      case 'Functions': return FUNCTION_DOCS.filter((x) => has(x.name + x.doc)).map((x) => ({ key: x.name, label: x.signature, detail: x.doc, insert: x.name + '()', group: x.category, example: x.example }));
      case 'Code': return meta.codeFunctions.filter((x) => has(x.name)).map((x) => ({ key: x.name, label: `${x.name}(${x.params.join(', ')})`, detail: '', insert: `Code.${x.name}()` }));
      case 'Items': return meta.reportItems.filter(has).map((x) => ({ key: x, label: x, detail: '', insert: `ReportItems!${x}.Value` }));
    }
  }, [pick, q, meta]);

  const save = () => {
    onSave(text);
    onClose();
  };

  return (
    <Modal title={title} onClose={onClose} width={900} footer={
      <>
        <span className="muted grow">Ctrl+Enter saves, Ctrl+Space completes</span>
        <button type="button" className="btn" onClick={onClose}>Cancel</button>
        <button type="button" className="btn primary" onClick={save}>Save</button>
      </>
    }>
      <div className="expr-editor">
        <div className="code-box">
          <pre ref={back} aria-hidden="true">
            {isExpr ? <Highlighted text={text} tokens={tokens} problems={problems} /> : text}
            {'\n'}
          </pre>
          <textarea
            ref={area}
            value={text}
            spellCheck={false}
            aria-label="Expression"
            onScroll={(e) => {
              if (!back.current) return;
              back.current.scrollTop = e.currentTarget.scrollTop;
              back.current.scrollLeft = e.currentTarget.scrollLeft;
            }}
            onSelect={(e) => setCursor(e.currentTarget.selectionStart)}
            onChange={(e) => {
              setText(e.target.value);
              setCursor(e.target.selectionStart);
              const ch = e.target.value[e.target.selectionStart - 1] ?? '';
              setMenuOpen(/[\w!."(]/.test(ch));
              setActive(0);
            }}
            onBlur={() => setTimeout(() => setMenuOpen(false), 150)}
            onKeyDown={(e) => {
              e.stopPropagation();
              if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) return save();
              if (e.key === ' ' && e.ctrlKey) {
                e.preventDefault();
                setMenuOpen(true);
                return;
              }
              if (menuOpen && options.length > 0) {
                if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
                  e.preventDefault();
                  setActive((a) => (a + (e.key === 'ArrowDown' ? 1 : options.length - 1)) % options.length);
                } else if (e.key === 'Tab' || e.key === 'Enter') {
                  e.preventDefault();
                  insert(options[active] ?? options[0]);
                } else if (e.key === 'Escape') setMenuOpen(false);
              } else if (e.key === 'Escape') onClose();
            }}
          />
          {menuOpen && options.length > 0 && (
            <ul className="completions" role="listbox">
              {options.map((c, i) => (
                <li key={c.kind + c.label} role="option" aria-selected={i === active} className={i === active ? 'on' : ''} ref={i === active ? (el) => el?.scrollIntoView({ block: 'nearest' }) : undefined} onPointerDown={(e) => { e.preventDefault(); insert(c); }}>
                  <i className={`kind tk-${c.kind}`} />
                  <span>{c.label}</span>
                  {c.detail && <small>{c.detail}</small>}
                </li>
              ))}
            </ul>
          )}
        </div>
        <div className={`expr-result${result?.error || problems.some((p) => p.severity === 'error') ? ' bad' : ''}`} aria-live="polite">
          {problems.length > 0 ? problems.slice(0, 3).map((p, i) => <div key={i} className={p.severity}>{p.message}</div>)
            : result?.error ? <div className="error">{result.error}</div>
            : isExpr ? <div><span className="muted">With the sample data: </span>{result?.text === '' ? <em>blank</em> : result?.text}</div>
            : <div className="muted">Plain text. Start with = for an expression.</div>}
        </div>
        <div className="expr-browse">
          <div className="tabs small">
            {(['Fields', 'Parameters', 'Built-in', 'Functions', 'Code', 'Items'] as Pick[]).filter((p) => (p !== 'Code' || meta.codeFunctions.length) && (p !== 'Parameters' || meta.parameters.length)).map((p) => (
              <button key={p} type="button" className={p === pick ? 'on' : ''} onClick={() => setPick(p)}>{p}</button>
            ))}
            <input value={q} onChange={(e) => setQ(e.target.value)} placeholder="Filter" onKeyDown={(e) => e.stopPropagation()} />
          </div>
          <div className="browse-list">
            {list.slice(0, 300).map((x) => (
              <button key={x.key} type="button" title={'example' in x ? String(x.example) : x.insert} onClick={() => insertText(x.insert)}>
                <span className="mono">{x.label}</span>
                <small>{x.detail}</small>
              </button>
            ))}
            {list.length === 0 && <p className="empty">Nothing matches.</p>}
          </div>
        </div>
      </div>
    </Modal>
  );
}

function Highlighted({ text, tokens, problems }: { text: string; tokens: ReturnType<typeof tokenize>; problems: ReturnType<typeof diagnose> }) {
  const bad = (s: number, e: number) => problems.find((p) => p.start < e && p.end > s)?.severity;
  const out = [];
  let at = 0;
  for (const t of tokens) {
    if (t.start > at) out.push(text.slice(at, t.start));
    const b = bad(t.start, t.end);
    out.push(<span key={t.start} className={`tok tk-${t.type}${b ? ' tk-' + b : ''}`}>{text.slice(t.start, t.end)}</span>);
    at = t.end;
  }
  out.push(text.slice(at));
  return <>{out}</>;
}
