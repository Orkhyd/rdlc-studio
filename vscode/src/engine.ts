import { spawn, type ChildProcessWithoutNullStreams } from 'node:child_process';
import { existsSync } from 'node:fs';
import { join } from 'node:path';
import * as vscode from 'vscode';

/** Where the engine is and how to start it. */
export function engineCommand(extensionPath: string): { command: string; args: string[] } {
  const custom = vscode.workspace.getConfiguration('rdlcStudio').get<string>('enginePath')?.trim();
  const target = custom || join(extensionPath, 'engine', process.platform === 'win32' ? 'rdlc-studio.exe' : 'rdlc-studio.dll');
  if (!existsSync(target)) throw new Error(`The RDLC engine is missing at ${target}.`);
  return target.toLowerCase().endsWith('.dll') ? { command: 'dotnet', args: [target] } : { command: target, args: [] };
}

interface Pending { resolve: (v: unknown) => void; reject: (e: Error) => void }

/** The .NET engine (rdlc-studio stdio): one JSON request per line, answers in any order. Started on first use, restarted after a crash. */
export class Engine implements vscode.Disposable {
  private proc: ChildProcessWithoutNullStreams | null = null;
  private readonly pending = new Map<number, Pending>();
  private seq = 0;
  private chunks: Buffer[] = [];

  constructor(private readonly extensionPath: string, private readonly log: vscode.OutputChannel) {}

  call<T>(method: string, params: Record<string, unknown> = {}): Promise<T> {
    const proc = this.ensure();
    const id = ++this.seq;
    return new Promise<T>((resolve, reject) => {
      this.pending.set(id, { resolve: resolve as (v: unknown) => void, reject });
      proc.stdin.write(JSON.stringify({ id, method, params }) + '\n');
    });
  }

  private ensure(): ChildProcessWithoutNullStreams {
    if (this.proc) return this.proc;
    const { command, args } = engineCommand(this.extensionPath);
    this.log.appendLine(`starting ${command} ${args.join(' ')} stdio`);
    const proc = spawn(command, [...args, 'stdio'], { stdio: 'pipe', windowsHide: true });
    this.proc = proc;
    proc.stdout.on('data', (d: Buffer) => this.read(d));
    proc.stderr.on('data', (d: Buffer) => this.log.append(d.toString('utf8')));
    const fail = (message: string) => {
      if (this.proc !== proc) return;
      this.proc = null;
      this.chunks = [];
      for (const p of this.pending.values()) p.reject(new Error(message));
      this.pending.clear();
    };
    proc.on('error', (e: NodeJS.ErrnoException) => {
      this.log.appendLine('engine: ' + e.message);
      fail(e.code === 'ENOENT' && command === 'dotnet'
        ? 'RDLC Studio needs the .NET 8 runtime (or later). Install it from https://dotnet.microsoft.com/download and reload the window.'
        : `The RDLC engine could not start: ${e.message}`);
    });
    proc.on('exit', (code) => {
      this.log.appendLine(`engine stopped (${code})`);
      fail(`The RDLC engine stopped (code ${code}). Retry; see "RDLC: Show Engine Log" if it keeps happening.`);
    });
    proc.stdin.on('error', () => undefined);
    return proc;
  }

  private read(d: Buffer) {
    let start = 0;
    for (let i = 0; i < d.length; i++) {
      if (d[i] !== 10) continue;
      this.chunks.push(d.subarray(start, i));
      start = i + 1;
      const line = Buffer.concat(this.chunks).toString('utf8');
      this.chunks = [];
      if (line.trim()) this.answer(line);
    }
    if (start < d.length) this.chunks.push(d.subarray(start));
  }

  private answer(line: string) {
    let m: { id: number; result?: unknown; error?: { message: string } };
    try {
      m = JSON.parse(line);
    } catch {
      this.log.appendLine('engine said: ' + line.slice(0, 300));
      return;
    }
    const p = this.pending.get(m.id);
    if (!p) return;
    this.pending.delete(m.id);
    if (m.error) p.reject(new Error(m.error.message));
    else p.resolve(m.result);
  }

  dispose() {
    const p = this.proc;
    this.proc = null;
    p?.stdin.end();
    p?.kill();
  }
}
