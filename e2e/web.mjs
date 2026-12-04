// End-to-end test of the web designer. Drives a real browser against a throwaway copy of a report.
//   node e2e/web.mjs <server.exe> <report.rdl> [--keep]
// Needs playwright-core and Microsoft Edge or Chrome.
import { spawn } from 'node:child_process';
import { copyFileSync, mkdtempSync, readFileSync, writeFileSync, existsSync, readdirSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { basename, join } from 'node:path';
import { createRequire } from 'node:module';

const require = createRequire(process.env.PLAYWRIGHT_FROM ?? import.meta.url);
const { chromium } = require('playwright-core');

const [, , server, source] = process.argv;
const dir = mkdtempSync(join(tmpdir(), 'rdlc-e2e-'));
const file = join(dir, basename(source));
copyFileSync(source, file);
const child = spawn(server, [file, '--no-browser', '--port', '0'], { env: { ...process.env, RDLC_STUDIO_TOKEN: 'e2e', RDLC_STUDIO_SETTINGS: join(dir, 'settings', 'settings.json') }, stdio: ['ignore', 'pipe', 'inherit'] });
const url = await new Promise((r, no) => {
  child.stdout.on('data', (d) => {
    const m = String(d).match(/RDLC Studio: (\S+)/);
    if (m) r(m[1]);
  });
  child.on('exit', (c) => no(new Error('the server stopped with code ' + c)));
});

const browser = await chromium.launch({ channel: process.env.BROWSER_CHANNEL ?? 'msedge', headless: true });
const ctx = await browser.newContext({ viewport: { width: 1600, height: 950 }, permissions: ['clipboard-read', 'clipboard-write'] });
const page = await ctx.newPage();
const errors = [];
page.on('pageerror', (e) => errors.push(e.message + '\n' + (e.stack ?? '').split('\n').slice(1, 4).join('\n')));
// A refused edit answers 400: the browser logs it, the page shows a message.
page.on('console', (m) => m.type() === 'error' && !m.text().includes('status of 400') && errors.push('console: ' + m.text()));

let passed = 0;
let failed = 0;
const check = (ok, what, extra = '') => {
  if (ok) passed++;
  else {
    failed++;
    console.log('  FAIL', what, extra);
  }
};
const bytes = () => readFileSync(file);
const text = () => bytes().toString('utf8');
const diff = (a, b) => {
  const count = new Map();
  for (const l of a.split('\n')) count.set(l, (count.get(l) ?? 0) + 1);
  let added = 0;
  const addedLines = [];
  for (const l of b.split('\n')) {
    const n = count.get(l) ?? 0;
    if (n > 0) count.set(l, n - 1);
    else {
      added++;
      addedLines.push(l.trim());
    }
  }
  const removed = [...count.values()].reduce((x, y) => x + y, 0);
  return { removed, added, addedLines };
};
const state = (f) => page.evaluate(f);
const idle = async () => {
  await page.waitForFunction(() => window.rdlc.state().busy === 0 && !window.rdlc.state().drag, null, { timeout: 15000 });
  await page.waitForTimeout(60);
};
const rendered = () => page.waitForFunction(() => { const s = window.rdlc.state(); return s.render && !s.rendering && !s.renderStale; }, null, { timeout: 60000 });
const sel = () => state(() => window.rdlc.state().selection);
class Skip extends Error {}
const box = async (id) => {
  if (!id) throw new Skip('nothing suitable in this layout');
  // Big layouts do not fit: bring the item into view first, as a user would scroll to it.
  await page.evaluate((id) => {
    const el = document.querySelector(`.sheet [data-id="${CSS.escape(id)}"]`);
    if (!el) return;
    const r = window.rdlc.screenRect(el, window.rdlc.state().zoom);
    const c = document.querySelector('[data-canvas]').getBoundingClientRect();
    if (r.left < c.left || r.right > c.right - 12 || r.top < c.top + 18 || r.bottom > c.bottom - 12) el.scrollIntoView({ block: 'center', inline: 'center' });
  }, id);
  const b = await page.locator(`.sheet [data-id="${id}"]`).first().boundingBox();
  if (!b) throw new Error('no box for ' + id);
  return b;
};
const center = (b) => [b.x + b.width / 2, b.y + b.height / 2];
const drag = async (from, to, opts = {}) => {
  await page.mouse.move(...from);
  if (opts.key) await page.keyboard.down(opts.key);
  await page.mouse.down();
  const steps = opts.steps ?? 8;
  for (let i = 1; i <= steps; i++) await page.mouse.move(from[0] + ((to[0] - from[0]) * i) / steps, from[1] + ((to[1] - from[1]) * i) / steps);
  await page.mouse.up();
  if (opts.key) await page.keyboard.up(opts.key);
  await idle();
};
const undoAll = async (want) => {
  for (let i = 0; i < 12 && !bytes().equals(want); i++) {
    await page.keyboard.press('Control+z');
    await page.waitForTimeout(150);
    await idle();
  }
};
const step = async (name, f) => {
  const before = failed;
  try {
    await f();
  } catch (e) {
    if (e instanceof Skip) {
      console.log('skip', name, '(' + e.message + ')');
      return;
    }
    failed++;
    console.log('  ERROR', name + ':', e.message.split('\n')[0]);
    await page.screenshot({ path: join(dir, name.replace(/\W+/g, '_') + '.png') }).catch(() => undefined);
    await page.keyboard.press('Escape').catch(() => undefined);
    await page.keyboard.press('Escape').catch(() => undefined);
  }
  if (errors.length) {
    failed++;
    console.log('  PAGE ERROR', name + ':', errors.splice(0).join('\n'));
  }
  console.log(failed === before ? 'ok  ' : 'FAIL', name);
};

await page.goto(url);
await page.waitForSelector('.sheet .item', { timeout: 30000 });
const original = bytes();
const focusCanvas = () => page.locator('[data-canvas]').focus();

const pick = await state(() => {
  const l = window.rdlc.layout().list;
  // Real layouts stack items (hidden text boxes under tables): only use what a user can click.
  // Scrolled into view, it must fit in the canvas and be the topmost thing at its centre.
  const canvas = document.querySelector('[data-canvas]');
  const hittable = (id) => {
    const el = document.querySelector(`.sheet [data-id="${CSS.escape(id)}"]`);
    if (!el) return false;
    el.scrollIntoView({ block: 'center', inline: 'center' });
    const r = window.rdlc.screenRect(el, window.rdlc.state().zoom);
    const c = canvas.getBoundingClientRect();
    if (r.width < 6 || r.height < 6 || r.left < c.left || r.right > c.right - 12 || r.top < c.top + 18 || r.bottom > c.bottom - 12) return false;
    return document.elementFromPoint(r.x + r.width / 2, r.y + r.height / 2)?.closest('[data-id]')?.getAttribute('data-id') === id;
  };
  const textbox = (n) => n.item.type === 'Textbox' && (n.item.paragraphs ?? []).every((p) => p.runs.length === 1) && n.box.w > 40 && n.box.h > 8 && hittable(n.id);
  const free = l.filter((n) => textbox(n) && !n.item.inCell && n.path.length === 0)[0];
  const cell = l.find((n) => textbox(n) && n.cell?.area === 'body' && n.cell.colSpan === 1 && !n.item.hidden);
  let table, textInTable;
  for (const t of l.filter((n) => n.item.type === 'Tablix' && n.item.tablix.columns.length > 3)) {
    textInTable = l.find((n) => n.cell?.tablix === t.id && n.cell.area === 'body' && n.cell.col >= 1 && n.item.type === 'Textbox' && hittable(n.id));
    if (textInTable) { table = t; break; }
  }
  canvas.scrollTo(0, 0);
  return { free: free?.id, cell: cell?.id, table: table?.id, textInTable: textInTable?.id };
});
console.log('using', pick);

await step('renders', async () => {
  await rendered();
  const r = await state(() => ({ ok: window.rdlc.state().render.ok, e: window.rdlc.state().render.errors }));
  check(r.ok, 'report renders', JSON.stringify(r.e));
  await page.waitForSelector('.pdf-page canvas');
  check(bytes().equals(original), 'opening does not touch the file');
});

await step('click selects, escape climbs', async () => {
  await page.mouse.click(...center(await box(pick.cell)));
  check((await sel())[0] === pick.cell, 'cell selected', JSON.stringify(await sel()));
  check(await page.locator('.insp-head .badge').innerText() === 'Textbox', 'inspector shows the text box');
  await focusCanvas();
  await page.keyboard.press('Escape');
  check((await sel())[0] !== pick.cell, 'escape selects the container');
});

await step('inline edit, undo, redo', async () => {
  const [x, y] = center(await box(pick.cell));
  await page.mouse.dblclick(x, y);
  await page.waitForSelector('.inline-edit textarea');
  await page.keyboard.press('Control+a');
  await page.keyboard.type('Été & <b> "x"');
  await page.keyboard.press('Enter');
  await idle();
  const d = diff(original.toString('utf8'), text());
  check(d.removed <= 1 && d.added === 1, 'one line changed', JSON.stringify(d));
  check(text().includes('<Value>Été &amp; &lt;b&gt; "x"</Value>'), 'value is escaped', d.addedLines.join());
  check(bytes().subarray(0, 3).equals(original.subarray(0, 3)), 'BOM unchanged');
  check((text().match(/(?<!\r)\n/g) ?? []).length === (original.toString('utf8').match(/(?<!\r)\n/g) ?? []).length, 'line endings unchanged');
  await page.keyboard.press('Control+z');
  await page.waitForTimeout(200);
  await idle();
  check(bytes().equals(original), 'undo restores every byte');
  await page.keyboard.press('Control+y');
  await page.waitForTimeout(200);
  await idle();
  check(!bytes().equals(original), 'redo applies again');
  await undoAll(original);
});

await step('escape cancels inline edit', async () => {
  await page.mouse.dblclick(...center(await box(pick.cell)));
  await page.keyboard.type('zzz');
  await page.keyboard.press('Escape');
  await idle();
  check(bytes().equals(original), 'file untouched');
});

await step('drag moves an item', async () => {
  const b = await box(pick.free);
  const c = center(b);
  const at = () => state(`({ x: window.rdlc.layout().nodes.get(${JSON.stringify(pick.free)}).box.x, z: window.rdlc.state().zoom })`);
  const before = await at();
  await drag(c, [c[0] + 30, c[1] + 4]);
  const d = diff(original.toString('utf8'), text());
  check(d.added >= 1 && d.removed <= 3 && d.added <= 4, 'few lines changed', JSON.stringify(d));
  const after = await at();
  check(Math.abs((after.x - before.x) * before.z - 30) < 12, 'moved by the pointer distance', `${((after.x - before.x) * before.z).toFixed(1)} px on screen`);
  await undoAll(original);
  check(bytes().equals(original), 'undo');
});

await step('a click does not move anything', async () => {
  const c = center(await box(pick.free));
  await page.mouse.click(...c);
  await page.mouse.click(c[0] + 1, c[1] + 1);
  await idle();
  check(bytes().equals(original), 'file untouched');
});

await step('resize with a handle', async () => {
  await page.mouse.click(...center(await box(pick.free)));
  const h = await page.locator('.handle[data-handle="e"], .handle[data-handle="se"]').first().boundingBox();
  await drag([h.x + h.width / 2, h.y + h.height / 2], [h.x - 25, h.y + h.height / 2]);
  const d = diff(original.toString('utf8'), text());
  check(d.added >= 1 && d.added <= 3 && d.addedLines.some((l) => l.startsWith('<Width>')), 'width changed', JSON.stringify(d));
  await undoAll(original);
});

await step('arrow keys are one edit', async () => {
  await page.mouse.click(...center(await box(pick.free)));
  for (let i = 0; i < 6; i++) await page.keyboard.press('ArrowRight');
  await page.waitForTimeout(600);
  await idle();
  check(!bytes().equals(original), 'moved');
  await page.keyboard.press('Control+z');
  await page.waitForTimeout(250);
  await idle();
  check(bytes().equals(original), 'one undo is enough');
});

await step('ctrl+drag copies, delete removes', async () => {
  const c = center(await box(pick.free));
  await drag(c, [c[0] + 50, c[1] + 6], { key: 'Control' });
  const s = await sel();
  check(s.length === 1 && s[0] !== pick.free, 'copy selected', s.join());
  await page.keyboard.press('Delete');
  await idle();
  check(!text().includes(`Name="${s[0]}"`), 'copy deleted');
  await undoAll(original);
  check(bytes().equals(original), 'undo');
});

await step('copy and paste', async () => {
  await page.mouse.click(...center(await box(pick.free)));
  await page.keyboard.press('Control+c');
  await page.waitForTimeout(300);
  await page.keyboard.press('Control+v');
  await page.waitForTimeout(300);
  await idle();
  const s = await sel();
  check(s.length === 1 && s[0] !== pick.free && text().includes(`Name="${s[0]}"`), 'pasted', s.join());
  await undoAll(original);
});

await step('table: column divider', async () => {
  await page.mouse.click(...center(await box(pick.textInTable)));
  const dv = page.locator(`[data-divider="${pick.table}|col|1"]`);
  const b = await dv.boundingBox();
  const p = [b.x + b.width / 2, b.y + 5];
  await drag(p, [p[0] + 24, p[1]]);
  const d = diff(original.toString('utf8'), text());
  check(d.added >= 1 && d.added <= 2 && d.addedLines.every((l) => l.startsWith('<Width>')), 'only widths changed', JSON.stringify(d));
  await undoAll(original);
});

await step('table: insert column, row, delete, still renders', async () => {
  if (!pick.table) throw new Skip('no table with columns');
  const cols = await state(`window.rdlc.layout().nodes.get(${JSON.stringify(pick.table)}).item.tablix.columns.length`);
  await page.mouse.click(...center(await box(pick.textInTable)));
  await page.mouse.click(...center(await box(pick.textInTable)), { button: 'right' });
  await page.locator('.menu.context button', { hasText: 'Insert column right' }).click();
  await idle();
  check((await state(`window.rdlc.layout().nodes.get(${JSON.stringify(pick.table)}).item.tablix.columns.length`)) === cols + 1, 'column added');
  await rendered();
  check(await state(() => window.rdlc.state().render.ok), 'renders with the new column', JSON.stringify(await state(() => window.rdlc.state().render.errors)));
  await page.keyboard.press('Delete');
  await idle();
  check((await state(`window.rdlc.layout().nodes.get(${JSON.stringify(pick.table)}).item.tablix.columns.length`)) === cols, 'column deleted');
  await undoAll(original);
  const rows = await state(`window.rdlc.layout().nodes.get(${JSON.stringify(pick.table)}).item.tablix.rows.length`);
  await page.mouse.click(...center(await box(pick.textInTable)));
  await page.locator('.btn', { hasText: 'Row below' }).click();
  await idle();
  check((await state(`window.rdlc.layout().nodes.get(${JSON.stringify(pick.table)}).item.tablix.rows.length`)) === rows + 1, 'row added');
  await rendered();
  check(await state(() => window.rdlc.state().render.ok), 'renders with the new row', JSON.stringify(await state(() => window.rdlc.state().render.errors)));
  await focusCanvas();
  await undoAll(original);
  check(bytes().equals(original), 'undo');
});

await step('table: header cells insert rows and columns', async () => {
  // A header cell stands for the body rows beside it (row header) or the columns under it (column header).
  const heads = await page.evaluate(() => {
    const l = window.rdlc.layout().list;
    const seen = {};
    for (const n of l) {
      const c = n.cell;
      if (!c || n.item.type !== 'Textbox' || seen[c.area]) continue;
      if ((c.area === 'row' && c.row >= 0) || (c.area === 'column' && c.col >= 0)) seen[c.area] = { id: n.id, tablix: c.tablix };
    }
    return seen;
  });
  if (!heads.row && !heads.column) throw new Skip('no table with header cells');
  for (const [area, h] of Object.entries(heads)) {
    const count = () => state(`(() => { const t = window.rdlc.layout().nodes.get(${JSON.stringify(h.tablix)}).item.tablix; return ${area === 'row' ? 't.rows.length' : 't.columns.length'}; })()`);
    const before = await count();
    await page.mouse.click(...center(await box(h.id)));
    await page.mouse.click(...center(await box(h.id)), { button: 'right' });
    await page.locator('.menu.context button', { hasText: area === 'row' ? 'Insert row below' : 'Insert column right' }).click();
    await idle();
    check((await count()) === before + 1, `${area} header: ${area} added`);
    await rendered();
    check(await state(() => window.rdlc.state().render.ok), `${area} header: still renders`, JSON.stringify(await state(() => window.rdlc.state().render.errors)));
    await focusCanvas();
    await undoAll(original);
    check(bytes().equals(original), `${area} header: undo`);
  }
});

await step('drag a field onto a cell and onto the page', async () => {
  await page.locator('.tabs button', { hasText: 'Data' }).click();
  await page.waitForSelector('.chip:visible');
  const named = page.locator('.chip:visible', { hasText: /No/ });
  const chip = (await named.count()) ? named.first() : page.locator('.chip:visible').first();
  const name = await chip.locator('span').innerText();
  // With the mouse, as a user does: in tight rows a divider lies over the text and the drop must still reach the cell.
  const target = center(await box(pick.cell));
  await drag(center(await chip.boundingBox()), target, { steps: 12 });
  await idle();
  check(text().includes(`Fields!${name}.Value`) && diff(original.toString('utf8'), text()).added <= 1, 'cell bound to ' + name, JSON.stringify(diff(original.toString('utf8'), text())));
  await focusCanvas();
  await undoAll(original);
  await page.locator('.tabs button', { hasText: 'Outline' }).click();
});

await step('format from the inspector', async () => {
  await page.mouse.click(...center(await box(pick.free)));
  await page.locator('.panel.right [title^="Bold"]').click();
  await idle();
  const bold = diff(original.toString('utf8'), text());
  check(bold.addedLines.some((l) => /FontWeight/.test(l)), 'bold written', JSON.stringify(bold));
  const size = page.locator('.panel.right .field', { hasText: 'Size' }).locator('input').first();
  await size.fill('13');
  await size.press('Enter');
  await idle();
  check(text().includes('<FontSize>13pt</FontSize>'), 'size written with its unit');
  await focusCanvas();
  await undoAll(original);
  check(bytes().equals(original), 'undo');
});

await step('rejects nonsense politely', async () => {
  await page.mouse.click(...center(await box(pick.free)));
  const left = page.locator('.panel.right .field', { hasText: 'Left' }).locator('input').first();
  await left.fill('abc');
  await left.press('Enter');
  await page.waitForSelector('.toast.error');
  check(bytes().equals(original), 'file untouched');
  await left.press('Escape');
  await focusCanvas();
});

await step('expression editor', async () => {
  await page.mouse.click(...center(await box(pick.cell)));
  await focusCanvas();
  await page.keyboard.press('F4');
  await page.waitForSelector('.expr-editor textarea');
  await page.keyboard.press('Control+a');
  await page.keyboard.type('=IIf(1 = 1, "yes", "no") & Fie');
  await page.waitForSelector('.completions li');
  await page.keyboard.press('Tab');
  await page.waitForTimeout(100);
  const v = await page.locator('.expr-editor .code-box textarea').inputValue();
  check(/Fields!/.test(v), 'completion inserted', v);
  await page.keyboard.press('Control+a');
  await page.keyboard.type('=IIf(1 = 1, "yes", "no")');
  await page.waitForTimeout(200);
  check((await page.locator('.expr-result').innerText()).includes('yes'), 'live result', await page.locator('.expr-result').innerText());
  await page.keyboard.press('Control+Enter');
  await idle();
  check(text().includes('=IIf(1 = 1, "yes", "no")'), 'expression saved');
  await focusCanvas();
  await undoAll(original);
});

await step('preview click selects', async () => {
  await rendered();
  await page.waitForSelector('.spot');
  // A spot the pointer can reach (links nest: the inner one wins).
  const target = await page.evaluate(() => {
    const selected = window.rdlc.state().selection;
    for (const s of [...document.querySelectorAll('.spot')].slice(2)) {
      if (selected.includes(s.dataset.spot)) continue;
      s.scrollIntoView({ block: 'center' });
      const r = s.getBoundingClientRect();
      if (r.width < 4 || r.height < 4) continue;
      if (document.elementFromPoint(r.x + r.width / 2, r.y + r.height / 2) === s) return { id: s.dataset.spot, x: r.x + r.width / 2, y: r.y + r.height / 2 };
    }
    return null;
  });
  if (!target) throw new Skip('no clickable spot');
  const id = target.id;
  await page.mouse.click(target.x, target.y);
  check((await sel())[0] === id, 'item selected from the PDF', `${await sel()} vs ${id}`);
});

await step('external edit reloads', async () => {
  const t = /<TopMargin>/.test(text()) ? text().replace(/<TopMargin>[^<]*<\/TopMargin>/, '<TopMargin>1.23cm</TopMargin>') : text().replace(/<Page>/, '<Page><TopMargin>1.23cm</TopMargin>');
  writeFileSync(file, t);
  await page.waitForFunction(() => window.rdlc.state().doc.model.page.top.raw === '1.23cm', null, { timeout: 8000 });
  check(true, 'reloaded');
  const shown = await page.locator('.sheet .item').count();
  const broken = t.replace('</Body>', '</Bod>');
  writeFileSync(file, broken);
  await page.waitForSelector('.banner.warn', { timeout: 8000 });
  check(shown > 0 && (await page.locator('.sheet .item').count()) === shown, 'last good design stays');
  writeFileSync(file, original);
  await page.waitForFunction(() => !window.rdlc.state().problem, null, { timeout: 8000 });
  check(bytes().equals(original), 'recovered');
});

await step('marquee and align', async () => {
  const b = await state(() => {
    const l = window.rdlc.layout();
    const band = l.bands[0];
    const kids = l.list.filter((n) => n.item.parent === band.id);
    return { n: kids.length, band: band.id };
  });
  if (b.n < 2) return;
  const paper = await page.locator('.band .paper').first().boundingBox();
  // Start on bare paper, away from the edges (the panel splitter sits on the left one).
  const start = await page.evaluate(([x0, y0, w, h]) => {
    for (let y = y0 + 3; y < y0 + h - 3; y += 3)
      for (let x = x0 + w - 6; x > x0 + 15; x -= 6) if (document.elementFromPoint(x, y)?.classList.contains('paper')) return [x, y];
    return null;
  }, [paper.x, paper.y, paper.width, paper.height]);
  if (!start) return;
  const far = [start[0] > paper.x + paper.width / 2 ? paper.x + 15 : paper.x + paper.width - 4, start[1] > paper.y + paper.height / 2 ? paper.y + 2 : paper.y + paper.height - 2];
  await drag(start, far);
  const s = await sel();
  check(s.length >= 2, 'several selected', s.join());
  const lefts = await page.evaluate(() => new Set(window.rdlc.state().selection.map((id) => Math.round(window.rdlc.layout().nodes.get(id)?.box.x ?? 0))).size);
  await page.locator('[title="Left edges"]').click();
  await idle();
  check(lefts === 1 || !bytes().equals(original), 'aligned');
  await focusCanvas();
  await undoAll(original);
  check(bytes().equals(original), 'undo');
});

await step('add each item type', async () => {
  const png = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==', 'base64');
  for (const t of ['text box', 'table', 'rectangle', 'line', 'image']) {
    await focusCanvas();
    await page.keyboard.press('Escape');
    await page.keyboard.press('Escape');
    const add = page.locator(`[title="Add a ${t}"], [title="Add an ${t}"]`);
    if (t === 'image') {
      const chooser = page.waitForEvent('filechooser');
      await add.click();
      await (await chooser).setFiles({ name: 'my logo.png', mimeType: 'image/png', buffer: png });
      await page.waitForTimeout(400);
    } else await add.click();
    await idle();
    check((await sel()).length === 1, 'added ' + t);
  }
  await rendered();
  check(await state(() => window.rdlc.state().render.ok), 'renders with all of them', JSON.stringify(await state(() => window.rdlc.state().render.errors)));
  await focusCanvas();
  await undoAll(original);
  check(bytes().equals(original), 'undo');
});

await step('sample data dialog', async () => {
  await page.locator('[title="Data used for the preview"]').click();
  await page.waitForSelector('.data-dialog table');
  await page.locator('.data-dialog input.num').fill('3');
  await page.locator('.data-dialog .btn', { hasText: 'Generate' }).click();
  await page.waitForTimeout(800);
  check((await state(() => window.rdlc.state().settings.lines)) === 3, 'line count kept');
  const ds = await state(() => JSON.parse(window.rdlc.state().data.json));
  check(Object.keys(ds).length > 0, 'data regenerated');
  await page.keyboard.press('Escape');
  await page.waitForTimeout(100);
  check((await page.locator('.modal').count()) === 0, 'escape closes the dialog');
});

await step('xml view', async () => {
  await page.locator('[title="XML"]').click();
  await page.waitForFunction(() => document.querySelector('.xml-view textarea')?.value.length > 1000);
  check(true, 'shown');
  await page.locator('[title="Design and preview"]').click();
  check(bytes().equals(original), 'file untouched');
});

await step('narrow window', async () => {
  await page.setViewportSize({ width: 900, height: 700 });
  await page.waitForTimeout(300);
  const over = await page.evaluate(() => document.documentElement.scrollWidth > window.innerWidth);
  check(!over, 'no horizontal page scroll');
  await page.screenshot({ path: join(dir, 'narrow.png') });
  await page.setViewportSize({ width: 1600, height: 950 });
});

check(!readdirSync(dir).some((f) => f.endsWith('.tmp~')), 'no temporary files left');
check(existsSync(file) && bytes().equals(original), 'the report ends as it started');
await browser.close();
child.kill();
console.log(`${passed}/${passed + failed} checks passed`, failed ? '(artifacts in ' + dir + ')' : '');
process.exit(failed ? 1 : 0);
