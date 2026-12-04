import { randomBytes } from 'node:crypto';
import { basename, dirname, extname, join } from 'node:path';
import * as vscode from 'vscode';
import type { Engine } from './engine';

// Shapes shared with the webview (frontend/src/host/types.ts).
interface DataState { json: string; source: string; file?: string | null; notes: string[] }
interface DataReply { json: string; source: string; notes: string[]; rows: Record<string, number> }
interface Snippet { id: string; start: number; end: number; startLine: number; endLine: number; xml: string }
interface RenderReply { ok: boolean; files: string[]; errors: { message: string }[] }
type Model = { hash: string } & Record<string, unknown>;

const config = () => vscode.workspace.getConfiguration('rdlcStudio');
const settings = () => ({ lines: config().get<number>('sampleLines') ?? 5, documents: config().get<number>('sampleDocuments') ?? 1, culture: config().get<string>('culture') ?? '' });

/** One designer tab. The TextDocument is the truth: designer edits go through it, so VS Code's undo, save and diff all work. */
class Session implements vscode.Disposable {
  private readonly subscriptions: vscode.Disposable[] = [];
  private readonly path: string;
  private alPath: string | null = null;
  private data: DataState | null = null;
  /** Text the webview's model was built from. */
  private shown = '';
  private refreshTimer: NodeJS.Timeout | undefined;
  private locateTimer: NodeJS.Timeout | undefined;
  private saveTimer: NodeJS.Timeout | undefined;

  constructor(
    private readonly document: vscode.TextDocument,
    readonly panel: vscode.WebviewPanel,
    private readonly engine: Engine,
    private readonly log: vscode.OutputChannel,
  ) {
    this.path = document.uri.fsPath;
    this.subscriptions.push(
      panel.webview.onDidReceiveMessage((m) => void this.receive(m)),
      vscode.workspace.onDidChangeTextDocument((e) => {
        if (e.document !== document || e.contentChanges.length === 0) return;
        const undo = e.reason === vscode.TextDocumentChangeReason.Undo || e.reason === vscode.TextDocumentChangeReason.Redo;
        if (undo && panel.active) this.saveSoon();
        this.refreshSoon(undo ? 'undo' : 'external');
      }),
      vscode.window.onDidChangeTextEditorSelection((e) => {
        if (e.textEditor.document !== document || e.kind === vscode.TextEditorSelectionChangeKind.Command || !panel.visible) return;
        clearTimeout(this.locateTimer);
        this.locateTimer = setTimeout(() => void this.locate(e.selections[0].active), 150);
      }),
    );
    if (document.uri.scheme === 'file') {
      const stem = basename(this.path, extname(this.path));
      const watcher = vscode.workspace.createFileSystemWatcher(new vscode.RelativePattern(vscode.Uri.file(dirname(this.path)), `${stem}.data.{json,xml,xlsx}`));
      const changed = (uri: vscode.Uri) => void this.sidecarChanged(uri.fsPath);
      this.subscriptions.push(watcher, watcher.onDidChange(changed), watcher.onDidCreate(changed));
    }
  }

  private get text() {
    return this.document.getText();
  }

  private post(event: unknown) {
    void this.panel.webview.postMessage({ event });
  }

  // ---- requests from the webview ------------------------------------------------------------------------------------

  private async receive(m: { id: number; method: string; params?: Record<string, unknown> }) {
    try {
      const result = await this.handle(m.method, m.params ?? {});
      void this.panel.webview.postMessage({ reply: m.id, result: result ?? null });
    } catch (e) {
      const message = e instanceof Error ? e.message : String(e);
      if (!(e instanceof Error) || !message) this.log.appendLine(`${m.method}: ${String(e)}`);
      void this.panel.webview.postMessage({ reply: m.id, error: message || 'Something went wrong.' });
    }
  }

  private async handle(method: string, p: Record<string, unknown>): Promise<unknown> {
    switch (method) {
      case 'open': {
        if (this.alPath === null) {
          const link = await this.engine.call<{ alPath?: string } | null>('al.link', { path: this.path }).catch(() => null);
          this.alPath = link?.alPath ?? '';
        }
        const doc = await this.docState(this.text);
        if (!this.data) this.data = await this.loadData();
        return { doc, data: this.data, settings: settings() };
      }
      case 'apply':
        return this.apply(p.ops as unknown[]);
      case 'undo':
        await vscode.commands.executeCommand('undo');
        return null;
      case 'redo':
        await vscode.commands.executeCommand('redo');
        return null;
      case 'copy':
        return this.engine.call('copy', { xml: this.text, ids: p.ids });
      case 'image':
        return this.engine.call('image', { xml: this.text, name: p.name });
      case 'snippet':
        return { ...(await this.engine.call<Snippet>('snippet', { xml: this.text, id: p.id })), path: this.path };
      case 'reveal':
        return this.reveal(String(p.id));
      case 'text':
        return { xml: this.text };
      case 'setText': {
        const xml = String(p.xml);
        const model = await this.engine.call<Model>('model', this.args(xml));
        await this.replace(xml);
        return { info: this.info(), model };
      }
      case 'render':
        return this.engine.call('render', { ...this.args(this.text), data: this.data?.json, format: 'PDF', mapItems: true, culture: settings().culture });
      case 'export':
        return this.export(String(p.format));
      case 'data.generate': {
        const d = await this.engine.call<DataReply>('data.generate', { ...this.args(this.text), lines: p.lines, documents: settings().documents });
        return this.setData(d, null);
      }
      case 'data.import': {
        const d = await this.engine.call<DataReply>('data.import', { xml: this.text, text: p.text, base64: p.base64 });
        return this.setData(d, null);
      }
      case 'data.pick': {
        const picked = await vscode.window.showOpenDialog({
          canSelectMany: false,
          defaultUri: vscode.Uri.file(dirname(this.path)),
          openLabel: 'Use this data',
          filters: { 'Report data (JSON, BC dataset XML, BC data-only Excel)': ['json', 'xml', 'xlsx'] },
        });
        if (!picked?.[0]) return null;
        const d = await this.engine.call<DataReply>('data.import', { xml: this.text, file: picked[0].fsPath });
        return this.setData(d, picked[0].fsPath);
      }
      case 'data.set': {
        const d = await this.engine.call<DataReply>('data.import', { xml: this.text, text: p.json });
        return this.setData(d, this.data?.file ?? null);
      }
      case 'data.save': {
        const target = join(dirname(this.path), basename(this.path, extname(this.path)) + '.data.json');
        await vscode.workspace.fs.writeFile(vscode.Uri.file(target), Buffer.from(this.data?.json ?? '{}', 'utf8'));
        this.data = { ...(this.data ?? { json: '{}', notes: [] }), source: 'json', file: target };
        return { path: target };
      }
      case 'settings': {
        if (typeof p.lines === 'number') await config().update('sampleLines', Math.max(1, Math.min(200, Math.round(p.lines))), vscode.ConfigurationTarget.Global);
        if (typeof p.culture === 'string') await config().update('culture', p.culture, vscode.ConfigurationTarget.Global);
        return settings();
      }
      case 'clipboard.write':
        await vscode.env.clipboard.writeText(String(p.text));
        return null;
      case 'clipboard.read':
        return { text: await vscode.env.clipboard.readText() };
      case 'ai':
        return { message: await askAi(String(p.text)) };
      default:
        throw new Error(`Unknown request '${method}'.`);
    }
  }

  private args(xml: string) {
    return { xml, path: this.path, alPath: this.alPath || undefined };
  }

  private info() {
    return { path: this.path, name: basename(this.path), alPath: this.alPath || null, canUndo: true, canRedo: true, dirty: this.document.isDirty };
  }

  private async docState(xml: string) {
    const model = await this.engine.call<Model>('model', this.args(xml));
    this.shown = xml;
    return { info: this.info(), model };
  }

  private async apply(ops: unknown[]) {
    const before = this.text;
    const version = this.document.version;
    const r = await this.engine.call<{ xml: string; ids: string[]; model: Model }>('apply', { ...this.args(before), ops });
    if (this.document.version !== version) throw new Error('The layout changed while this edit was applied. Try again.');
    let model = r.model;
    if (r.xml !== before) {
      await this.replace(r.xml);
      // VS Code may have normalised line endings in the inserted text: describe what is really there.
      if (this.text !== r.xml) model = await this.engine.call<Model>('model', this.args(this.text));
      this.shown = this.text;
      this.saveSoon();
    }
    return { ids: r.ids, doc: { info: this.info(), model } };
  }

  /** Replaces only the part that changed, so the undo step and the diff stay small. */
  private async replace(next: string) {
    const old = this.text;
    if (old === next) return;
    let start = 0;
    const max = Math.min(old.length, next.length);
    while (start < max && old.charCodeAt(start) === next.charCodeAt(start)) start++;
    let end = 0;
    while (end < max - start && old.charCodeAt(old.length - 1 - end) === next.charCodeAt(next.length - 1 - end)) end++;
    // Never cut a CRLF or a surrogate pair in two.
    const unsafe = (s: string, i: number) => i > 0 && i < s.length && ((s[i - 1] === '\r' && s[i] === '\n') || (s.charCodeAt(i) >= 0xdc00 && s.charCodeAt(i) <= 0xdfff));
    while (start > 0 && (unsafe(old, start) || unsafe(next, start))) start--;
    while (end > 0 && (unsafe(old, old.length - end) || unsafe(next, next.length - end))) end--;
    const edit = new vscode.WorkspaceEdit();
    edit.replace(this.document.uri, new vscode.Range(this.document.positionAt(start), this.document.positionAt(old.length - end)), next.slice(start, next.length - end));
    this.shown = next;
    if (!(await vscode.workspace.applyEdit(edit))) throw new Error('VS Code refused the edit (is the file read-only?).');
  }

  private saveSoon() {
    if (!config().get<boolean>('saveAfterEdit')) return;
    clearTimeout(this.saveTimer);
    this.saveTimer = setTimeout(() => {
      if (this.document.isDirty && !this.document.isClosed) void this.document.save();
    }, 400);
  }

  // ---- changes from elsewhere -----------------------------------------------------------------------------------------

  private refreshSoon(reason: 'undo' | 'external') {
    clearTimeout(this.refreshTimer);
    this.refreshTimer = setTimeout(() => void this.refresh(reason), reason === 'undo' ? 0 : 200);
  }

  /** The text changed outside the designer (undo, the XML editor, an AI agent, git): show it. */
  private async refresh(reason: 'undo' | 'external') {
    const xml = this.text;
    if (xml === this.shown) return;
    try {
      const doc = await this.docState(xml);
      if (this.text === xml) this.post({ type: 'doc', doc, reason });
    } catch (e) {
      // Half-typed XML: keep showing the last good layout.
      if (this.text === xml) this.post({ type: 'problem', message: e instanceof Error ? e.message : String(e) });
    }
  }

  private async locate(pos: vscode.Position) {
    if (this.text !== this.shown) return;
    const r = await this.engine.call<{ id: string | null }>('locate', { xml: this.text, offset: this.document.offsetAt(pos) }).catch(() => null);
    if (r?.id) this.post({ type: 'select', id: r.id });
  }

  private async sidecarChanged(file: string) {
    const current = this.data?.file;
    const ours = current && current.toLowerCase() === file.toLowerCase();
    if (!ours && this.data?.source !== 'generated') return;
    try {
      const d = await this.engine.call<DataReply>('data.import', { xml: this.text, file });
      if (Object.values(d.rows).reduce((a, b) => a + b, 0) === 0 || d.json === this.data?.json) return;
      this.post({ type: 'data', data: this.setData(d, file) });
    } catch (e) {
      this.log.appendLine(`${file}: ${e instanceof Error ? e.message : e}`);
    }
  }

  private setData(d: DataReply, file: string | null): DataState {
    this.data = { json: d.json, source: d.source, file, notes: d.notes };
    return this.data;
  }

  private async loadData(): Promise<DataState> {
    const stem = join(dirname(this.path), basename(this.path, extname(this.path)));
    for (const ext of ['.data.json', '.data.xml', '.data.xlsx']) {
      try {
        await vscode.workspace.fs.stat(vscode.Uri.file(stem + ext));
      } catch {
        continue;
      }
      try {
        const d = await this.engine.call<DataReply>('data.import', { xml: this.text, file: stem + ext });
        if (Object.values(d.rows).some((n) => n > 0)) return this.setData(d, stem + ext);
      } catch (e) {
        this.log.appendLine(`${stem + ext}: ${e instanceof Error ? e.message : e}`);
      }
    }
    const d = await this.engine.call<DataReply>('data.generate', { ...this.args(this.text), lines: settings().lines, documents: settings().documents });
    return this.setData(d, null);
  }

  // ---- commands -------------------------------------------------------------------------------------------------------------

  async reveal(id?: string) {
    const visible = vscode.window.visibleTextEditors.find((e) => e.document === this.document);
    const options: vscode.TextDocumentShowOptions = { viewColumn: visible?.viewColumn ?? vscode.ViewColumn.Beside, preserveFocus: false };
    if (id) {
      const s = await this.engine.call<Snippet>('snippet', { xml: this.text, id });
      options.selection = new vscode.Range(this.document.positionAt(s.start), this.document.positionAt(s.start));
      const editor = await vscode.window.showTextDocument(this.document, options);
      const range = new vscode.Range(this.document.positionAt(s.start), this.document.positionAt(s.end));
      editor.revealRange(range, vscode.TextEditorRevealType.AtTop);
      return null;
    }
    await vscode.window.showTextDocument(this.document, options);
    return null;
  }

  command(name: string) {
    this.post({ type: 'command', name });
  }

  async export(format: string) {
    const r = await this.engine.call<RenderReply>('render', { ...this.args(this.text), data: this.data?.json, format, culture: settings().culture });
    if (!r.ok) throw new Error(r.errors[0]?.message ?? 'The report could not be rendered.');
    const stem = basename(this.path, extname(this.path));
    const target = await vscode.window.showSaveDialog({
      defaultUri: vscode.Uri.file(join(dirname(this.path), `${stem}.${format}`)),
      filters: { [format.toUpperCase()]: [format] },
      saveLabel: 'Export',
    });
    if (!target) return null;
    const uris = r.files.map((_, i) => (r.files.length === 1 ? target : target.with({ path: target.path.replace(/(\.[^./]+)?$/, `-${i + 1}$1`) })));
    await Promise.all(r.files.map((f, i) => vscode.workspace.fs.writeFile(uris[i], Buffer.from(f, 'base64'))));
    void vscode.window.showInformationMessage(`Exported ${basename(uris[0].fsPath)}${uris.length > 1 ? ` and ${uris.length - 1} more` : ''}.`, 'Open').then((a) => {
      if (a) void vscode.env.openExternal(uris[0]);
    });
    return null;
  }

  dispose() {
    clearTimeout(this.refreshTimer);
    clearTimeout(this.locateTimer);
    if (this.saveTimer) {
      clearTimeout(this.saveTimer);
      if (config().get<boolean>('saveAfterEdit') && this.document.isDirty && !this.document.isClosed) void this.document.save();
    }
    this.subscriptions.forEach((s) => s.dispose());
  }
}

async function askAi(text: string): Promise<string> {
  const command = config().get<string>('aiCommand')?.trim();
  if (command) {
    await vscode.commands.executeCommand(command, text);
    return 'Sent to your AI assistant.';
  }
  await vscode.env.clipboard.writeText(text);
  return 'Context copied: paste it in your AI assistant.';
}

export class DesignerProvider implements vscode.CustomTextEditorProvider {
  static readonly viewType = 'rdlcStudio.designer';
  private readonly sessions = new Set<Session>();
  private last: Session | undefined;

  constructor(private readonly context: vscode.ExtensionContext, private readonly engine: Engine, private readonly log: vscode.OutputChannel) {}

  get active(): Session | undefined {
    for (const s of this.sessions) if (s.panel.active) return s;
    return this.last && this.sessions.has(this.last) ? this.last : undefined;
  }

  resolveCustomTextEditor(document: vscode.TextDocument, panel: vscode.WebviewPanel): void {
    const media = vscode.Uri.joinPath(this.context.extensionUri, 'media');
    panel.webview.options = { enableScripts: true, localResourceRoots: [media] };
    panel.webview.html = this.html(panel.webview, media);
    const session = new Session(document, panel, this.engine, this.log);
    this.sessions.add(session);
    this.last = session;
    panel.onDidChangeViewState(() => {
      if (panel.active) this.last = session;
    });
    panel.onDidDispose(() => {
      this.sessions.delete(session);
      session.dispose();
    });
  }

  private html(webview: vscode.Webview, media: vscode.Uri) {
    const nonce = randomBytes(16).toString('base64');
    const js = webview.asWebviewUri(vscode.Uri.joinPath(media, 'app.js'));
    const css = webview.asWebviewUri(vscode.Uri.joinPath(media, 'app.css'));
    const csp = [
      "default-src 'none'",
      `img-src ${webview.cspSource} data: blob:`,
      `style-src ${webview.cspSource} 'unsafe-inline'`,
      `font-src ${webview.cspSource} data:`,
      `script-src 'nonce-${nonce}' 'wasm-unsafe-eval'`,
      'worker-src blob:',
      'connect-src data: blob:',
    ].join('; ');
    return `<!doctype html>
<html lang="en">
<head>
<meta charset="UTF-8">
<meta http-equiv="Content-Security-Policy" content="${csp}">
<meta name="viewport" content="width=device-width, initial-scale=1.0">
<link rel="stylesheet" href="${css}">
<title>RDLC Designer</title>
</head>
<body class="vscode">
<div id="root"></div>
<script type="module" nonce="${nonce}" src="${js}"></script>
</body>
</html>`;
  }
}
