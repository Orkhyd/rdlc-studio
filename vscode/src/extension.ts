import * as vscode from 'vscode';
import { DesignerProvider } from './designer';
import { Engine, engineCommand } from './engine';

export function activate(context: vscode.ExtensionContext) {
  const log = vscode.window.createOutputChannel('RDLC Studio');
  const engine = new Engine(context.extensionPath, log);
  const designer = new DesignerProvider(context, engine, log);

  const layoutUri = (arg?: unknown): vscode.Uri | undefined => {
    if (arg instanceof vscode.Uri) return arg;
    const tab = vscode.window.tabGroups.activeTabGroup.activeTab?.input;
    if (tab instanceof vscode.TabInputText || tab instanceof vscode.TabInputCustom) return tab.uri;
    return vscode.window.activeTextEditor?.document.uri;
  };

  const withDesigner = (run: (s: NonNullable<DesignerProvider['active']>) => unknown) => () => {
    const s = designer.active;
    if (!s) return void vscode.window.showInformationMessage('Open an RDLC layout in the designer first.');
    return Promise.resolve(run(s)).catch((e) => vscode.window.showErrorMessage(e instanceof Error ? e.message : String(e)));
  };

  context.subscriptions.push(
    log,
    engine,
    vscode.window.registerCustomEditorProvider(DesignerProvider.viewType, designer, {
      webviewOptions: { retainContextWhenHidden: true },
      supportsMultipleEditorsPerDocument: false,
    }),
    vscode.commands.registerCommand('rdlcStudio.openDesigner', async (arg?: unknown) => {
      const uri = layoutUri(arg);
      if (!uri || !/\.rdlc?$/i.test(uri.path)) return void vscode.window.showInformationMessage('Open an .rdlc or .rdl layout first.');
      await vscode.commands.executeCommand('vscode.openWith', uri, DesignerProvider.viewType);
    }),
    vscode.commands.registerCommand('rdlcStudio.showXml', withDesigner((s) => s.reveal())),
    vscode.commands.registerCommand('rdlcStudio.exportPdf', withDesigner((s) => s.export('pdf'))),
    vscode.commands.registerCommand('rdlcStudio.refreshPreview', withDesigner((s) => s.command('render'))),
    vscode.commands.registerCommand('rdlcStudio.editData', withDesigner((s) => s.command('data'))),
    vscode.commands.registerCommand('rdlcStudio.showLog', () => log.show()),
    vscode.commands.registerCommand('rdlcStudio.setupAgents', () => setupAgents(context)),
    vscode.commands.registerCommand('rdlcStudio.newFromPdf', (arg?: unknown) => newFromPdf(engine, arg instanceof vscode.Uri ? arg : undefined)),
  );

  void reopenInDesigner();

  // Copilot agent mode finds the engine's MCP tools by itself.
  const lm = vscode.lm as unknown as {
    registerMcpServerDefinitionProvider?: (id: string, p: { provideMcpServerDefinitions(): unknown[] }) => vscode.Disposable;
  };
  const Stdio = (vscode as unknown as { McpStdioServerDefinition?: new (label: string, command: string, args: string[]) => unknown }).McpStdioServerDefinition;
  if (lm.registerMcpServerDefinitionProvider && Stdio) {
    context.subscriptions.push(
      lm.registerMcpServerDefinitionProvider('rdlcStudio.mcp', {
        provideMcpServerDefinitions: () => {
          try {
            const { command, args } = engineCommand(context.extensionPath);
            return [new Stdio('RDLC Studio', command, [...args, 'mcp'])];
          } catch {
            return [];
          }
        },
      }),
    );
  }
}

/** Glob of workbench.editorAssociations (*, **, ?, {a,b}) against a path; a glob without "/" looks at the file name. */
function globMatch(glob: string, path: string): boolean {
  let rx = '';
  for (let i = 0; i < glob.length; i++) {
    const c = glob[i];
    if (c === '*') {
      if (glob[i + 1] === '*') { rx += '.*'; i++; if (glob[i + 1] === '/') i++; }
      else rx += '[^/]*';
    } else if (c === '?') rx += '[^/]';
    else if (c === '{') rx += '(?:';
    else if (c === '}') rx += ')';
    else if (c === ',') rx += '|';
    else rx += c.replace(/[.+^$()|[\]\\]/g, '\\$&');
  }
  const subject = glob.includes('/') ? path.replace(/\\/g, '/') : path.split(/[\\/]/).pop()!;
  return new RegExp('^' + rx + '$', 'i').test(subject);
}

/**
 * Files given to VS Code when it starts open before it knows the editors of extensions, so they come up as text even when
 * the designer is the chosen default. Once started, honour that choice.
 */
async function reopenInDesigner() {
  const associations = vscode.workspace.getConfiguration('workbench').get<Record<string, string>>('editorAssociations') ?? {};
  const globs = Object.entries(associations).filter(([, id]) => id === DesignerProvider.viewType).map(([glob]) => glob);
  if (globs.length === 0) return;
  for (const group of vscode.window.tabGroups.all) {
    for (const tab of group.tabs) {
      const input = tab.input;
      if (!(input instanceof vscode.TabInputText) || !/\.rdlc?$/i.test(input.uri.path) || tab.isDirty) continue;
      if (!globs.some((g) => globMatch(g, input.uri.fsPath))) continue;
      await vscode.commands.executeCommand('vscode.openWith', input.uri, DesignerProvider.viewType, { viewColumn: group.viewColumn, preserveFocus: !tab.isActive });
      const stale = group.tabs.find((t) => t.input instanceof vscode.TabInputText && t.input.uri.toString() === input.uri.toString());
      if (stale) await vscode.window.tabGroups.close(stale);
    }
  }
}

/**
 * A layout drafted from a printed page (the PDF a client sends as the model): every text, fill, rule and picture in place.
 * With a model layout of the same BC report, the draft starts with its dataset, ready to bind.
 */
async function newFromPdf(engine: Engine, given?: vscode.Uri) {
  const pdf = given ?? (await vscode.window.showOpenDialog({ canSelectMany: false, openLabel: 'Trace this PDF', filters: { PDF: ['pdf'] } }))?.[0];
  if (!pdf) return;
  const layouts = await vscode.workspace.findFiles('**/*.{rdl,rdlc}', '**/{node_modules,.alpackages,bin,obj}/**', 500);
  type Pick = vscode.QuickPickItem & { uri?: vscode.Uri };
  const choice = await vscode.window.showQuickPick<Pick>(
    [
      { label: 'No dataset yet', description: 'Bind the texts later', uri: undefined },
      ...layouts.map((u) => ({ label: vscode.workspace.asRelativePath(u), description: 'Use the dataset, parameters and code of this layout', uri: u })),
    ],
    { title: 'Start from the dataset of an existing layout of the same report?', matchOnDescription: true },
  );
  if (!choice) return;
  const folder = vscode.Uri.joinPath(choice.uri ?? pdf, '..');
  const name = pdf.path.split('/').pop()!.replace(/\.pdf$/i, '').replace(/[^A-Za-z0-9_-]+/g, '') || 'Traced';
  const target = await vscode.window.showSaveDialog({ defaultUri: vscode.Uri.joinPath(folder, name + '.rdl'), filters: { 'RDLC layout': ['rdl', 'rdlc'] }, saveLabel: 'Create layout' });
  if (!target) return;
  await vscode.window.withProgress({ location: vscode.ProgressLocation.Notification, title: 'Tracing the PDF…' }, async () => {
    const likeXml = choice.uri ? Buffer.from(await vscode.workspace.fs.readFile(choice.uri)).toString('utf8').replace(/^\uFEFF/, '') : undefined;
    const r = await engine.call<{ xml: string; notes: string[]; texts: number; boxes: number; rules: number; images: number }>('trace', { file: pdf.fsPath, likeXml });
    await vscode.workspace.fs.writeFile(target, Buffer.concat([Buffer.from([0xef, 0xbb, 0xbf]), Buffer.from(r.xml, 'utf8')]));
    await vscode.commands.executeCommand('vscode.openWith', target, DesignerProvider.viewType);
    const summary = `Traced ${r.texts} texts, ${r.boxes} boxes, ${r.rules} rules, ${r.images} pictures. Next: bind the texts to fields and turn repeated lines into a table.`;
    void vscode.window.showInformationMessage([summary, ...r.notes].join(' '));
  }).then(undefined, (e) => vscode.window.showErrorMessage(e instanceof Error ? e.message : String(e)));
}

async function setupAgents(context: vscode.ExtensionContext) {
  const { command, args } = engineCommand(context.extensionPath);
  const quote = (s: string) => (/[\s"]/.test(s) ? `"${s.replace(/"/g, '\\"')}"` : s);
  const line = [command, ...args, 'mcp'].map(quote).join(' ');
  const pick = await vscode.window.showQuickPick(
    [
      { label: 'Claude Code', detail: 'Adds the rdlc-studio MCP server to your Claude Code user settings (claude mcp add --scope user).', id: 'claude' },
      { label: 'Copy the server command', detail: line, id: 'copy' },
    ],
    { title: 'Let AI agents inspect, edit and render RDLC layouts', placeHolder: 'GitHub Copilot already sees it in agent mode.' },
  );
  if (!pick) return;
  if (pick.id === 'copy') {
    await vscode.env.clipboard.writeText(line);
    return void vscode.window.showInformationMessage('Command copied. Register it as a stdio MCP server in your agent.');
  }
  const terminal = vscode.window.createTerminal({ name: 'RDLC Studio setup' });
  terminal.show();
  terminal.sendText(`claude mcp add --scope user rdlc-studio ${[command, ...args].map(quote).join(' ')} mcp`);
}

export function deactivate() {}
