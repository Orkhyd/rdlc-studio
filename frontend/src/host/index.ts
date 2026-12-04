import type { Host } from './types';
import { createVsCodeHost, vscodeApi } from './vscode';
import { createWebHost } from './web';

export const host: Host = vscodeApi ? createVsCodeHost(vscodeApi) : createWebHost();
export * from './types';
