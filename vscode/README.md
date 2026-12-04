# RDLC Studio

Design Business Central and NAV RDLC layouts (`.rdlc`, `.rdl`) inside VS Code, with a live preview rendered by the real
RDLC engine (the one BC uses). No BC environment, no publish, no deployment.

## Open a layout

- Right-click an `.rdlc` or `.rdl` file in the Explorer, then **Open in RDLC Designer**.
- Or, with the XML open, click the layout icon in the editor title bar.
- To always open layouts in the designer: right-click the file, **Open With…**, **Configure default editor for '*.rdl'**.

The designer edits the same document as the text editor: undo and redo (`Ctrl+Z`, `Ctrl+Y`), save, the diff and source
control all work as usual. Untouched XML stays byte-identical, and the file keeps its BOM and line endings.

## What you get

- The page as it prints, with sample values from realistic data, beside the PDF from the real engine.
- Select, move, resize, align, copy and paste items; edit text in place (double-click) or as an expression (`F4`).
- Tables: drag column and row dividers, insert or delete columns and rows (also from the header cells of grouped
  tables), merge cells, edit groups, filters and sorting.
- Drag dataset fields onto cells or onto the page.
- Click in the PDF to select the item that printed it.
- **Show XML** opens the XML beside the designer at the selected item; moving the cursor in the XML selects on the canvas.
- Engine errors and warnings point to the item and its line.

## Sample data

The preview needs data. RDLC Studio builds it from the dataset, the AL report (or report extension) found in the same
project, and the layout's own filters, so filtered tables still print. For an exact preview, use real data: in Business
Central, run the report, choose **Send to** > **XML Document** (or **Microsoft Excel Document (data only)**), then in the
designer **Sample data** > **Use a BC export…**. The preview then matches the real print: same rows, number formats
from the report's formatters, numbers and dates in the region of the user who printed it, text kept exactly as BC sent
it. Save it next to the layout (`<layout>.data.json`, `.xml` or `.xlsx`) and it is picked up automatically, also by AI
agents.

## From a client's PDF

Right-click a PDF, **New Layout from a PDF…** (or the command of that name). Pick an existing layout of the same BC
report to start with its dataset, then where to save. The new layout has every text, coloured block, rule and picture
of the page at its exact place, with its font, size and colour; bands as high as the page become the page background so
they continue on every page. The texts are still the client's sample values: bind them to fields and turn the repeated
lines into a table, by hand or with an agent (below). A scanned PDF holds a picture of the page, not its text, and
cannot be traced.

## With an AI agent

Agents edit the XML file; the designer follows every change on disk at once, so you see each step without deploying.

- **Ask AI** (in the inspector) hands the selected items' XML, their line numbers and the engine's messages to your
  assistant: to the command in `rdlcStudio.aiCommand`, or to the clipboard.
- **RDLC: Let AI Agents Render Layouts (MCP)** registers the engine as an MCP server for Claude Code. Agents can then
  inspect a layout, apply structured edits, render it to images and read the errors themselves. GitHub Copilot's agent
  mode sees the server without any setup. Tools: `rdlc_inspect`, `rdlc_edit`, `rdlc_render` (pages as images),
  `rdlc_check`, `rdlc_sample_data` and `rdlc_trace_pdf` (a client's PDF to a first layout).
- What agents get from the tools: every edit operation documented with its arguments, a `group` operation that adds a
  row group with its header and subtotal rows, sizes in `cm`/`mm`/`in`/`pt` or pixels, an edit reply that lists each
  created item and where it is, page counts and any page on request, and an outline of one item with its styles and
  empty cells.
- For layouts traced from a client's PDF: the top bar goes to the page header, and the legal line and page number go to
  the page footer. Agents can delete or move everything inside a region of the page. Moving items into a rectangle or
  a table cell keeps their place on the page. `group` with path `""` builds a customer group around a whole table
  (letterhead once per customer, column headers repeated on every page). `rdlc_check` warns when a row set to repeat
  on each page cannot repeat. Sample data can hold several documents (`documents: 2`), each with its own lines and
  with balances that add up.
- For datasets that mix several data items (an invoice's lines, VAT lines and totals): `rdlc_inspect` names the column
  that tells their rows apart, and a new table takes its dataset and filters in the same operation. Group page breaks
  take `ResetPageNumber`, so each document of a print counts its own pages. On a big layout, `rdlc_inspect` leaves the
  styles out unless asked.
- `rdlc_check` warns when an item passes the body's right edge by as little as 0.002cm, which makes the engine add a
  page. A traced layout gets side margins from the content and keeps the model's field types. A region leaves tables
  out, and a dry run names every item it would touch.

## Settings

| Setting | Default | |
| --- | --- | --- |
| `rdlcStudio.saveAfterEdit` | `true` | Save after each change made in the designer, so builds and agents see it at once. |
| `rdlcStudio.sampleLines` | `5` | Detail lines in generated sample data. |
| `rdlcStudio.sampleDocuments` | `1` | Documents in generated sample data (customers of a statement, invoices of a batch), each with its own lines. |
| `rdlcStudio.culture` | empty | Culture of the preview, such as `fr-FR`. Empty uses the report's language. |
| `rdlcStudio.aiCommand` | empty | Command that receives the **Ask AI** context. |
| `rdlcStudio.enginePath` | empty | Another `rdlc-studio` engine to use. |

## Requirements

The .NET 8 runtime (or later). Windows is fully supported; the engine also runs on Linux and macOS through `dotnet`.
