import react from '@vitejs/plugin-react';
import { defineConfig } from 'vite';

// `vite build` makes the site served by the local server; `vite build --mode vscode` makes the VS Code webview.
export default defineConfig(({ mode }) => ({
  plugins: [react()],
  base: './',
  build: {
    target: 'es2023',
    outDir: mode === 'vscode' ? '../vscode/media' : '../server/wwwroot',
    emptyOutDir: true,
    chunkSizeWarningLimit: 4000,
    assetsInlineLimit: 100_000_000,
    cssCodeSplit: false,
    rollupOptions: {
      output: { entryFileNames: 'app.js', assetFileNames: 'app[extname]', codeSplitting: false },
    },
  },
  server: {
    port: 5178,
    proxy: {
      '/rpc': { target: 'http://127.0.0.1:5179', headers: { Origin: 'http://127.0.0.1:5179' } },
      '/events': { target: 'http://127.0.0.1:5179', headers: { Origin: 'http://127.0.0.1:5179' } },
    },
  },
}));
