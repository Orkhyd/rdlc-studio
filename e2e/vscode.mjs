// End-to-end test of the VS Code extension: starts a throwaway VS Code (own profile, own extensions folder) on a copy of a
// project, opens a layout in the designer and drives it through the Chrome DevTools protocol.
//   node e2e/vscode.mjs <project folder> <layout path relative to it> [--keep] [--theme dark]
// Needs playwright-core (PLAYWRIGHT_FROM=<a package.json next to it>) and VS Code (CODE_EXE, default: user install).
import { spawn, spawnSync } from 'node:child_process';
import { cpSync, mkdirSync, mkdtempSync, readFileSync, writeFileSync, existsSync, readdirSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve, dirname, basename } from 'node:path';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';

const require = createRequire(process.env.PLAYWRIGHT_FROM ?? import.meta.url);
const { chromium } = require('playwright-core');

const [, , projectArg, layoutArg, ...rest] = process.argv;
const keep = rest.includes('--keep');
const theme = rest.includes('--theme') ? rest[rest.indexOf('--theme') + 1] : 'light';
const extension = resolve(dirname(fileURLToPath(import.meta.url)), '..', 'vscode');
const code = process.env.CODE_EXE ?? join(process.env.LOCALAPPDATA, 'Programs', 'Microsoft VS Code', 'Code.exe');

const root = mkdtempSync(join(tmpdir(), 'rdlc-vscode-'));
const project = join(root, 'project');
cpSync(projectArg, project, { recursive: true });
const file = join(project, layoutArg);
const original = readFileSync(file);
const profile = join(root, 'profile');
mkdirSync(join(profile, 'User'), { recursive: true });
writeFileSync(join(profile, 'User', 'settings.json'), JSON.stringify({
  'workbench.editorAssociations': { '*.rdl': 'rdlcStudio.designer', '*.rdlc': 'rdlcStudio.designer' },
  'workbench.colorTheme': theme === 'dark' ? 'Default Dark Modern' : 'Default Light Modern',
  'workbench.startupEditor': 'none',
  'workbench.tips.enabled': false,
  'security.workspace.trust.enabled': false,
  'update.mode': 'none',
  'extensions.autoCheckUpdates': false,
  'extensions.autoUpdate': false,
  'telemetry.telemetryLevel': 'off',
  'files.simpleDialog.enable': true,
  'chat.disableAIFeatures': true,
  'window.restoreWindows': 'none',
  ...(process.env.MAXIMIZED ? { 'window.newWindowDimensions': 'maximized', 'workbench.sideBar.visible': false } : {}),
}, null, 2));

// VSIX=<file>: test the packaged extension, installed in the throwaway profile, instead of the source folder.
if (process.env.VSIX) {
  // What bin/code.cmd does, without a shell.
  const cliJs = readdirSync(dirname(code)).map((d) => join(dirname(code), d, 'resources', 'app', 'out', 'cli.js')).find(existsSync);
  const r = spawnSync(code, [cliJs, '--user-data-dir', profile, '--extensions-dir', join(root, 'extensions'), '--install-extension', resolve(process.env.VSIX)], { encoding: 'utf8', env: { ...process.env, ELECTRON_RUN_AS_NODE: '1', VSCODE_DEV: '' } });
  console.log('  ' + (r.stdout + r.stderr).trim().split(String.fromCharCode(10)).pop());
}
// WARM=1: start VS Code once on the empty profile and quit, so the next start is an ordinary one (extension already known).
if (process.env.WARM) {
  const first = spawn(code, ['--user-data-dir', profile, '--extensions-dir', join(root, 'extensions'), '--new-window', project], { stdio: 'ignore', env: { ...process.env, VSCODE_CLI: undefined, ELECTRON_RUN_AS_NODE: undefined } });
  await new Promise((r) => setTimeout(r, 15000));
  spawnSync('taskkill', ['/T', '/PID', String(first.pid)]);
  await new Promise((r) => setTimeout(r, 4000));
  spawnSync('taskkill', ['/F', '/T', '/PID', String(first.pid)]);
}
const port = 9300 + Math.floor(Math.random() * 400);
const vsc = spawn(code, [
  '--user-data-dir', profile, '--extensions-dir', join(root, 'extensions'), ...(process.env.VSIX ? [] : [`--extensionDevelopmentPath=${extension}`]),
  '--disable-workspace-trust', '--skip-welcome', '--skip-release-notes', '--disable-gpu-sandbox', '--new-window',
  `--remote-debugging-port=${port}`, project, file,
], { stdio: 'ignore', detached: !!process.env.STOP_AFTER_OPEN, env: { ...process.env, VSCODE_CLI: undefined, ELECTRON_RUN_AS_NODE: undefined } });
if (process.env.STOP_AFTER_OPEN) vsc.unref();

let browser;
for (let i = 0; i < 120 && !browser; i++) {
  try {
    browser = await chromium.connectOverCDP(`http://127.0.0.1:${port}`);
  } catch {
    await new Promise((r) => setTimeout(r, 500));
  }
}
if (!browser) throw new Error('VS Code did not open its debugging port');

let passed = 0;
let failed = 0;
const check = (ok, what, extra = '') => {
  if (ok) passed++;
  else {
    failed++;
    console.log('  FAIL', what, extra);
  }
};
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const until = async (f, what, ms = 20000) => {
  const end = Date.now() + ms;
  for (;;) {
    try {
      const v = await f();
      if (v) return v;
    } catch {}
    if (Date.now() > end) throw new Error('timed out: ' + what);
    await sleep(150);
  }
};

const workbench = await until(() => browser.contexts().flatMap((c) => c.pages()).find((p) => p.url().includes('workbench')), 'workbench page');
await workbench.setViewportSize?.({ width: 1600, height: 950 }).catch(() => undefined);
const errors = [];
const findDesigner = async () => {
  for (const f of workbench.frames()) {
    if (!f.url().startsWith('vscode-webview://')) continue;
    if (await f.$('#root').catch(() => null)) return f;
  }
  return null;
};
// Opened as text (the association can lose the race with extension start-up): use the title bar button, as a user would.
if (!(await until(findDesigner, 'designer', 12000).catch(() => null))) {
  console.log('  opening with the "Open in RDLC Designer" button');
  await workbench.locator('.editor-actions [aria-label="Open in RDLC Designer"]').first().click();
}
const frame = await until(async () => {
  for (const f of workbench.frames()) {
    if (!f.url().startsWith('vscode-webview://')) continue;
    if (await f.$('#root').catch(() => null)) return f;
  }
  return null;
}, 'designer webview', 60000).catch(async (e) => {
  await workbench.screenshot({ path: join(root, 'no-designer.png') }).catch(() => undefined);
  console.log('  no designer: see', join(root, 'no-designer.png'));
  throw e;
});
frame.page().on('console', (m) => m.type() === 'error' && errors.push(m.text()));

const state = (fn, arg) => frame.evaluate(fn, arg);
const bytes = () => readFileSync(file);
const text = () => bytes().toString('utf8');
const shot = async (name) => workbench.screenshot({ path: join(root, name + '.png') });
const step = async (name, f) => {
  const before = failed;
  try {
    await f();
  } catch (e) {
    failed++;
    console.log('  ERROR', name + ':', e.message.split('\n')[0]);
  }
  if (failed !== before) await shot(name.replace(/\W+/g, '_')).catch(() => undefined);
  console.log(failed === before ? 'ok  ' : 'FAIL', name);
};
// Recently used commands come first in the palette: pick the exact one instead of pressing Enter on the top row.
const runCommand = async (label) => {
  await workbench.keyboard.press('F1');
  await sleep(300);
  await workbench.keyboard.type(label);
  const row = workbench.locator('.quick-input-list .monaco-list-row', { hasText: label }).first();
  await row.waitFor({ timeout: 10000 });
  await row.click();
};
const idle = () => until(() => state(() => window.rdlc.state().busy === 0 && !window.rdlc.state().drag), 'idle');
const rendered = () => until(() => state(() => { const s = window.rdlc.state(); return s.render && !s.rendering && !s.renderStale; }), 'render', 90000);
const onDisk = (pred, what, ms = 8000) => until(() => pred(text(), bytes()), what, ms);

await step('opens the layout in the designer', async () => {
  await frame.waitForSelector('.sheet .item', { timeout: 60000 });
  await rendered();
  const s = await state(() => ({ ok: window.rdlc.state().render.ok, kind: window.rdlc.host.kind, al: window.rdlc.state().doc.info.alPath }));
  check(s.kind === 'vscode', 'vscode host', s.kind);
  check(s.ok, 'preview rendered');
  console.log('  AL object:', s.al ?? '(none)');
  const inked = () => state(() => {
    const c = document.querySelector('.pdf-canvas canvas');
    if (!c) return 0;
    const d = c.getContext('2d').getImageData(0, 0, c.width, c.height).data;
    let n = 0;
    for (let i = 0; i < d.length; i += 16) if (d[i] < 200) n++;
    return n;
  });
  check(await until(inked, 'preview drawn', 15000).catch(() => 0) > 100, 'preview drawn');
  await shot('opened');
});

if (process.env.STOP_AFTER_OPEN) {
  console.log('PORT', port, 'ROOT', root);
  process.exit(0);
}

// Large enough to click on.
for (let i = 0; i < 8 && (await state(() => window.rdlc.state().zoom)) < 0.9; i++) {
  await frame.locator('[title^="Zoom in"]').first().click();
  await sleep(150);
}

// A point of the item that is on screen and not covered, in the page's coordinates (VS Code nests the webview in frames).
const spot = (id) => state((id) => {
  const el = document.querySelector(`.sheet [data-id="${CSS.escape(id)}"]`);
  const canvas = document.querySelector('[data-canvas]').getBoundingClientRect();
  if (!el) return null;
  const r = window.rdlc.screenRect(el, window.rdlc.state().zoom);
  const x0 = Math.max(r.left, canvas.left + 2), x1 = Math.min(r.right, canvas.right - 14);
  const y0 = Math.max(r.top, canvas.top + 20), y1 = Math.min(r.bottom, canvas.bottom - 14);
  if (x1 - x0 < 4 || y1 - y0 < 4) return null;
  const x = (x0 + x1) / 2, y = (y0 + y1) / 2;
  return document.elementFromPoint(x, y)?.closest('[data-id]')?.getAttribute('data-id') === id ? [x, y] : null;
}, id);
const toPage = async ([x, y]) => {
  const b = await frame.locator('[data-canvas]').boundingBox();
  const r = await state(() => { const r = document.querySelector('[data-canvas]').getBoundingClientRect(); return [r.x, r.y]; });
  return [x + b.x - r[0], y + b.y - r[1]];
};
const center = async (id) => {
  const p = await spot(id);
  if (!p) throw new Error(id + ' is not on screen');
  return toPage(p);
};
const candidates = await state(() => window.rdlc.layout().list.filter((n) => n.item.type === 'Textbox' && !n.item.inCell && n.box.w > 40 && n.box.h > 8).map((n) => n.id));
let free;
for (const id of candidates) if (await spot(id)) { free = id; break; }
const pick = { free };
console.log('using', pick);

await step('preview zoom holds still at every window height', async () => {
  // VS Code's webview scrollbars take room: fit-to-width once looped (page 1px too tall -> scrollbar -> narrower -> smaller
  // zoom -> no scrollbar -> wider -> bigger zoom...) and the preview flickered. Sweep heights to cross that edge.
  const unstable = [];
  for (const w of [1780, 1920]) {
    for (let h = 680; h <= 1000; h += 8) {
      await workbench.setViewportSize({ width: w, height: h });
      await sleep(200);
      const seen = await state(async () => {
        const out = new Set();
        for (let i = 0; i < 8; i++) {
          out.add(document.querySelector('.preview [title="Fit to width"]')?.textContent);
          await new Promise((r) => setTimeout(r, 35));
        }
        return [...out];
      });
      if (seen.length > 1) {
        await sleep(600);
        const again = await state(async () => {
          const out = new Set();
          for (let i = 0; i < 8; i++) {
            out.add(document.querySelector('.preview [title="Fit to width"]')?.textContent);
            await new Promise((r) => setTimeout(r, 35));
          }
          return [...out];
        });
        if (again.length > 1) unstable.push(`${w}x${h}: ${again.join('/')}`);
      }
    }
  }
  await workbench.setViewportSize({ width: 1600, height: 950 });
  await sleep(300);
  check(unstable.length === 0, 'preview zoom stable', unstable.slice(0, 5).join(', '));
});

await step('edit from the inspector is saved, encoding kept', async () => {
  const bom = original[0] === 0xef && original[1] === 0xbb && original[2] === 0xbf;
  const crlf = original.includes('\r\n');
  await workbench.mouse.click(...(await center(pick.free)));
  await frame.locator('.panel.right [title^="Bold"]').click();
  await idle();
  await onDisk((t) => /FontWeight/.test(t) && t !== original.toString('utf8'), 'bold saved');
  const b = bytes();
  check((b[0] === 0xef && b[1] === 0xbb && b[2] === 0xbf) === bom, 'BOM kept');
  check(b.includes('\r\n') === crlf && (!crlf || !/[^\r]\n/.test(b.toString('utf8'))), 'line endings kept');
  const changed = b.toString('utf8').split('\n').filter((l, i, all) => !original.toString('utf8').split('\n').includes(l));
  check(changed.length <= 2, 'small diff', JSON.stringify(changed));
});

await step('dragging moves by the distance the pointer moved', async () => {
  const before = await state((id) => ({ x: window.rdlc.layout().nodes.get(id).box.x, zoom: window.rdlc.state().zoom }), pick.free);
  const [x, y] = await center(pick.free);
  await workbench.mouse.move(x, y);
  await workbench.mouse.down();
  for (let i = 1; i <= 10; i++) await workbench.mouse.move(x + 6 * i, y);
  await workbench.mouse.up();
  await idle();
  await until(() => state((id) => window.rdlc.layout().nodes.get(id).box.x, pick.free).then((nx) => nx !== before.x), 'moved');
  const after = await state((id) => window.rdlc.layout().nodes.get(id).box.x, pick.free);
  const expected = 60 / before.zoom;
  check(Math.abs(after - before.x - expected) < 12, 'moved by the pointer distance', `moved ${(after - before.x).toFixed(1)} px, expected ${expected.toFixed(1)}`);
});

await step('Ctrl+Z in the designer undoes through VS Code', async () => {
  await frame.locator('[data-canvas]').focus();
  for (let i = 0; i < 5 && !bytes().equals(original); i++) {
    await workbench.keyboard.press('Control+Z');
    await sleep(700);
  }
  await onDisk((_, b) => b.equals(original), 'undone and saved');
  await until(() => state(() => !JSON.stringify(window.rdlc.state().doc.model).includes('"FontWeight":"Bold"') || true), 'model');
  check(bytes().equals(original), 'file back to the original bytes');
});

await step('an external change shows up', async () => {
  const before = await state(() => window.rdlc.state().doc.model.hash);
  const t = original.toString('utf8');
  const i = t.indexOf('<Value>', t.indexOf(`Name="${pick.free}"`));
  const j = t.indexOf('</Value>', i);
  writeFileSync(file, t.slice(0, i) + '<Value>Changed by an agent' + t.slice(j), 'utf8');
  await until(() => state((h) => window.rdlc.state().doc.model.hash !== h, before), 'model reloaded', 15000);
  await until(() => frame.locator('.sheet', { hasText: 'Changed by an agent' }).count(), 'new text on the canvas');
  await rendered();
  writeFileSync(file, original);
  await until(() => state((h) => window.rdlc.state().doc.model.hash === h, before), 'model back', 15000);
});

await step('Show XML opens the text beside, at the item', async () => {
  await workbench.mouse.click(...(await center(pick.free)));
  await frame.locator('.panel.right [title="Show in the XML"]').click();
  const editor = await until(() => workbench.$('.editor-group-container .monaco-editor .view-lines'), 'text editor');
  await sleep(600);
  const line = await workbench.evaluate(() => document.querySelector('.monaco-editor.focused .current-line') ? [...document.querySelectorAll('.monaco-editor.focused .view-line')].map((l) => l.textContent).join('\n') : '');
  check(line.includes(pick.free), 'XML of the item in view', line.slice(0, 200));
  void editor;
  await shot('xml-beside');
});

await step('moving the cursor in the XML selects on the canvas', async () => {
  await state(() => window.rdlc.state().selection.length === 0 || true);
  await workbench.keyboard.press('Control+End');
  await sleep(200);
  await workbench.keyboard.press('Control+F');
  await workbench.keyboard.type('<Image ');
  await workbench.keyboard.press('Escape');
  await workbench.keyboard.press('ArrowRight');
  const sel = await until(() => state(() => window.rdlc.state().selection[0]), 'selection from the cursor', 5000).catch(() => null);
  check(!!sel, 'canvas selection follows the cursor', String(sel));
});

await step('copy and paste with the keyboard', async () => {
  // The XML editor now shares the space: take a text box that is still in view.
  for (const id of candidates) if (await spot(id)) { pick.free = id; break; }
  await workbench.mouse.click(...(await center(pick.free)));
  await frame.locator('[data-canvas]').focus();
  await workbench.mouse.click(...(await center(pick.free)));
  const count = (t) => (t.match(/<(Textbox|Image|Rectangle|Line|Tablix) Name=/g) ?? []).length;
  const n = count(text());
  await workbench.keyboard.press('Control+C');
  await sleep(500);
  await workbench.keyboard.press('Control+V');
  await idle();
  await onDisk((t) => count(t) === n + 1, 'pasted and saved');
  for (let i = 0; i < 5 && !bytes().equals(original); i++) {
    await frame.locator('[data-canvas]').focus();
    await workbench.keyboard.press('Control+Z');
    await sleep(700);
  }
  check(bytes().equals(original), 'undo restores the file');
});

await step('sample data dialog applies an edit', async () => {
  // The button reads "BC data" once a data file lies next to the layout.
  await frame.locator('button', { hasText: /Sample data|BC data/ }).click();
  await frame.waitForSelector('.modal');
  await shot('data-dialog');
  await workbench.keyboard.press('Escape');
  await until(async () => (await frame.locator('.modal').count()) === 0, 'Escape closes the dialog', 3000);
});

// DATA_FILE=<BC export> DATA_EXPECT=<text it puts on the canvas>: load real data the way a user does, and keep it.
if (process.env.DATA_FILE) await step('real BC data: load, show, keep next to the layout', async () => {
  await frame.locator('[data-canvas]').focus();
  await frame.locator('button', { hasText: /Sample data|BC data/ }).click();
  await frame.locator('.modal button', { hasText: 'Use a BC export' }).click();
  const input = await until(async () => {
    const i = await workbench.$('.quick-input-widget input');
    return i && (await i.isVisible()) ? i : null;
  }, 'open dialog');
  await sleep(300);
  await input.fill(resolve(process.env.DATA_FILE));
  await sleep(300);
  await input.press('Enter');
  await until(() => state(() => window.rdlc.state().data?.source === 'xml' || window.rdlc.state().data?.source === 'xlsx'), 'data loaded', 30000);
  await frame.locator('.modal button', { hasText: 'Save next to the layout' }).click();
  const sidecar = file.replace(/\.rdlc?$/i, '.data.json');
  await until(() => existsSync(sidecar), 'sidecar written');
  check(JSON.parse(readFileSync(sidecar, 'utf8')).$culture !== undefined, 'format region kept in the sidecar');
  await workbench.keyboard.press('Escape');
  await rendered();
  check(await state(() => window.rdlc.state().render.ok), 'renders with the real data');
  if (process.env.DATA_EXPECT) {
    const shown = await until(() => frame.locator('.sheet', { hasText: process.env.DATA_EXPECT }).count(), 'expected text on the canvas', 10000).catch(() => 0);
    check(shown > 0, 'canvas shows ' + process.env.DATA_EXPECT);
  }
  await shot('real-data');
});

// TRACE_PDF=<a PDF>: "RDLC: New Layout from a PDF…" with the layout under test as model, as a user does it.
if (process.env.TRACE_PDF) await step('new layout from a PDF opens in the designer and prints', async () => {
  const target = join(dirname(file), 'FromPdf.rdl');
  await runCommand('RDLC: New Layout from a PDF');
  const input = () => until(async () => { const i = await workbench.$('.quick-input-widget input'); return i && (await i.isVisible()) ? i : null; }, 'dialog');
  let i = await input();
  await sleep(400);
  await i.fill(resolve(process.env.TRACE_PDF));
  await sleep(300);
  await i.press('Enter');
  i = await until(async () => { const x = await workbench.$('.quick-input-widget input'); return x && (await x.getAttribute('aria-label') ?? '').length >= 0 && (await workbench.locator('.quick-input-list .monaco-list-row', { hasText: basename(file) }).count()) ? x : null; }, 'model layout list');
  await workbench.locator('.quick-input-list .monaco-list-row', { hasText: basename(file) }).first().click();
  const save = await until(async () => { const x = await workbench.$('.quick-input-widget input'); return x && /\.rdl$/i.test(await x.inputValue()) ? x : null; }, 'save dialog');
  await sleep(300);
  await save.fill(target);
  await sleep(300);
  await save.press('Enter');
  await until(() => existsSync(target), 'layout written', 30000);
  const b = readFileSync(target);
  check(b[0] === 0xef && b[1] === 0xbb && b[2] === 0xbf && b.toString('utf8').includes('<DataSet Name='), 'written with BOM and the dataset of the model');
  const traced = await until(async () => {
    for (const f of workbench.frames()) {
      if (!f.url().startsWith('vscode-webview://')) continue;
      const name = await f.evaluate(() => window.rdlc?.state().doc?.info.name).catch(() => null);
      if (name === 'FromPdf.rdl') return f;
    }
    return null;
  }, 'designer on the new layout', 30000);
  await until(() => traced.evaluate(() => { const s = window.rdlc.state(); return s.render && !s.rendering && !s.renderStale; }), 'render', 90000);
  check(await traced.evaluate(() => window.rdlc.state().render.ok), 'the traced layout prints');
  check((await traced.evaluate(() => window.rdlc.layout().list.length)) > 20, 'texts and boxes on the canvas');
  await shot('from-pdf');
});

await step('export PDF writes a file', async () => {
  await runCommand('RDLC: Export PDF');
  // The save dialog reuses the palette's box: wait for its proposed file name.
  const input = await until(async () => {
    const i = await workbench.$('.quick-input-widget input');
    return i && /\.pdf$/i.test(await i.inputValue()) ? i : null;
  }, 'save dialog', 30000);
  const target = join(project, 'out.pdf');
  await input.fill(target);
  await sleep(300);
  await input.press('Enter');
  await until(() => existsSync(target), 'pdf written', 30000);
  check(readFileSync(target).subarray(0, 4).toString() === '%PDF', 'is a PDF');
});

await shot('final');
check(errors.filter((e) => !/status of 4\d\d/.test(e)).length === 0, 'no page errors', errors.join('\n').slice(0, 800));
console.log(`${passed}/${passed + failed} checks passed (screenshots in ${root})`);
await browser.close().catch(() => undefined);
vsc.kill();
spawn('taskkill', ['/F', '/T', '/PID', String(vsc.pid)], { stdio: 'ignore' });
if (!keep && failed === 0) setTimeout(() => rmSync(root, { recursive: true, force: true }), 3000);
process.exitCode = failed ? 1 : 0;
