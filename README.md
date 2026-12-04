# RDLC Studio

Visual designer for Business Central / NAV RDLC layouts with a live preview from the real RDLC engine
(ReportViewerCore), sample data built from the AL source, and tools for AI agents. No Business Central environment needed.

Live demo: https://rdlc-studio-demo.orkhyd.com

| Folder | What |
| --- | --- |
| `engine/` | Lossless editor (untouched XML stays byte-identical), layout model, renderer. |
| `data/` | Sample data from the dataset, the AL report or extension, and the layout's filters. |
| `cli/` | `rdlc-studio` command line: `render`, `check`, `inspect`, `edit`, `data`, `new`, `trace`, `compare`, `mcp`, `stdio`. |
| `server/` | Local web server for the browser version. |
| `frontend/` | The designer (React), built for the browser and for the VS Code webview. |
| `vscode/` | VS Code extension: a custom editor on the layout, the engine over stdio. |
| `e2e/` | Browser and VS Code end-to-end tests. |

## Use it

- **VS Code**: build the extension (below), install the `.vsix`, then right-click a layout and choose **Open in RDLC Designer**.
- **Browser**: `.\start-studio.ps1 path\to\layout.rdl`.
- **Agents**: `rdlc-studio mcp` is an MCP server (inspect, edit, render to images, check, trace a PDF, compare with a PDF).

## Build

```powershell
cd frontend; npm install; npx vite build; npx vite build --mode vscode; cd ..
dotnet build server -c Release
dotnet publish cli -c Release -o vscode/engine
cd vscode; npm install; npx tsc -p .; npx @vscode/vsce package --no-dependencies --allow-missing-repository --skip-license
```

## Test

```powershell
dotnet run --project engine.tests -c Release
dotnet run --project data.tests -c Release
```

## Docker

```
docker build -t rdlc-studio .
docker run --rm -p 127.0.0.1:4430:4430 rdlc-studio
```

The image runs the Linux web server in public sandbox mode (`RDLC_PUBLIC_MODE=true`): each visitor gets a private copy of
the bundled samples, and renders go to the Windows engine under Wine. Health check: `GET /api/health`.

## License

MIT, see `LICENSE`.
