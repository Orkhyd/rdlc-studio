// Contract between the UI and whatever hosts it (local web server, VS Code). Mirrors engine/Model.cs.

export interface Measure { raw: string; px: number; unit: string }
export type Style = Record<string, string>;

export interface RunModel { value: string; style: Style; markupType?: string }
export interface ParagraphModel { style: Style; runs: RunModel[] }

export interface FilterModel { expression: string; operator: string; values: string[]; dataType?: string }
export interface SortModel { expression: string; descending: boolean }

export interface MemberModel {
  path: string;
  group?: string;
  groupExpressions: string[];
  filters: FilterModel[];
  sort: SortModel[];
  pageBreak?: string;
  hidden?: string;
  toggleItem?: string;
  keepWithGroup?: string;
  repeatOnNewPage: boolean;
  keepTogether: boolean;
  hasHeader: boolean;
  first: number;
  count: number;
  members: MemberModel[];
}

export interface TablixCellModel { col: number; colSpan: number; item?: ItemModel }
export interface TablixRowModel { height: Measure; cells: TablixCellModel[] }
export interface HeaderCellModel { id: string; area: 'corner' | 'row' | 'column'; x: number; y: number; w: number; h: number; item?: ItemModel }

export interface TablixModel {
  columns: Measure[];
  rows: TablixRowModel[];
  rowMembers: MemberModel[];
  columnMembers: MemberModel[];
  headerCells: HeaderCellModel[];
  bodyX: number;
  bodyY: number;
  filters: FilterModel[];
  sort: SortModel[];
  noRowsMessage?: string;
  repeatColumnHeaders: boolean;
  repeatRowHeaders: boolean;
  keepTogether: boolean;
}

export type ItemType = 'Textbox' | 'Rectangle' | 'Line' | 'Image' | 'Tablix' | 'Subreport' | 'Chart' | 'GaugePanel' | 'Map' | 'CustomReportItem';

export interface ItemModel {
  id: string;
  type: ItemType;
  name: string;
  parent: string;
  inCell: boolean;
  left: Measure;
  top: Measure;
  width: Measure;
  height: Measure;
  zIndex: number;
  style: Style;
  hidden?: string;
  toggleItem?: string;
  toolTip?: string;
  hyperlink?: string;
  documentMapLabel?: string;
  canGrow?: boolean;
  canShrink?: boolean;
  keepTogether?: boolean;
  paragraphs?: ParagraphModel[];
  source?: string;
  value?: string;
  mimeType?: string;
  sizing?: string;
  pageBreak?: string;
  repeatWith?: string;
  dataSet?: string;
  children?: ItemModel[];
  tablix?: TablixModel;
}

export type BandId = 'header' | 'body' | 'footer';
export interface BandModel { id: BandId; height: Measure; printOnFirstPage: boolean; printOnLastPage: boolean; style: Style; items: ItemModel[] }
export interface FieldModel { name: string; dataField: string; type: string; dataItem?: string; source?: string }
export interface DataSetModel { name: string; fields: FieldModel[] }
export interface ParameterModel { name: string; dataType: string; default?: string; prompt?: string; multiValue: boolean }
export interface ImageModel { name: string; mimeType: string; bytes: number; hash: string }
export interface Issue { severity: 'error' | 'warning' | 'info'; message: string; itemId?: string }

export interface ReportModel {
  schema: string;
  unit: string;
  hash: string;
  language?: string;
  page: { width: Measure; height: Measure; left: Measure; right: Measure; top: Measure; bottom: Measure; columns: number; style: Style };
  bodyWidth: Measure;
  bands: BandModel[];
  dataSets: DataSetModel[];
  parameters: ParameterModel[];
  images: ImageModel[];
  code?: string;
  variables: { name: string; value: string }[];
  issues: Issue[];
  hasMultipleSections: boolean;
}

/** One edit; the vocabulary is documented in engine/Editor.cs. */
export interface Op {
  type: string;
  id?: string;
  ids?: string[];
  parent?: string;
  itemType?: string;
  name?: string;
  text?: string;
  paragraph?: number;
  run?: number;
  paragraphs?: { runs: { value: string; from?: number }[]; from?: number }[];
  x?: number;
  y?: number;
  w?: number;
  h?: number;
  boxes?: { id: string; x?: number; y?: number; w?: number; h?: number; parent?: string }[];
  props?: Record<string, string | null>;
  style?: Record<string, string | null>;
  mode?: string;
  row?: number;
  col?: number;
  count?: number;
  enabled?: boolean;
  axis?: string;
  path?: string;
  dataSet?: string;
  fields?: string[];
  expressions?: string[];
  filters?: FilterModel[];
  sort?: SortModel[];
  fragments?: string[];
  data?: string;
  mimeType?: string;
  value?: string;
}

export interface DocInfo {
  path: string;
  name: string;
  alPath?: string | null;
  canUndo: boolean;
  canRedo: boolean;
  dirty: boolean;
}

export interface DocState { info: DocInfo; model: ReportModel }

export type Row = Record<string, unknown>;

export interface DataState {
  /** JSON text: dataset name → rows, plus $parameters. */
  json: string;
  /** generated | json | xml | xlsx */
  source: string;
  /** File the data was read from, when it was. */
  file?: string | null;
  notes: string[];
}

export interface RenderMessage { code?: string; itemId?: string; property?: string; message: string }
export interface RenderReply { ok: boolean; durationMs: number; format: string; files: string[]; errors: RenderMessage[]; warnings: RenderMessage[] }

export interface Snippet { id: string; start: number; end: number; startLine: number; endLine: number; xml: string; path: string }

export interface Settings {
  /** Lines of generated sample data. */
  lines: number;
  /** Culture used to render; empty = the report's own. */
  culture: string;
}

export interface Session { doc: DocState | null; data: DataState | null; settings: Settings; problem?: string }

export interface ReportFile { name: string; path: string; folder: string; bytes: number; modified: number }

export type HostEvent =
  | { type: 'doc'; doc: DocState; reason: 'edit' | 'external' | 'undo' | 'open' }
  | { type: 'data'; data: DataState }
  | { type: 'problem'; message: string }
  | { type: 'select'; id: string }
  | { type: 'command'; name: string }
  | { type: 'connection'; ok: boolean };

export interface Host {
  kind: 'web' | 'vscode';
  open(): Promise<Session>;
  apply(ops: Op[], label: string): Promise<{ ids: string[]; doc: DocState }>;
  undo(): Promise<void>;
  redo(): Promise<void>;
  copy(ids: string[]): Promise<string[]>;
  image(name: string): Promise<{ mimeType: string; data: string } | null>;
  snippet(id: string): Promise<Snippet>;
  /** Shows the XML of an item: beside the designer in VS Code, in the XML view on the web. */
  reveal(id: string): Promise<void>;
  text(): Promise<string>;
  setText(xml: string): Promise<DocState>;
  render(): Promise<RenderReply>;
  /** Saves a rendered file where the user wants it. */
  exportFile(format: 'pdf' | 'docx' | 'xlsx' | 'png'): Promise<void>;
  generateData(lines: number): Promise<DataState>;
  importData(file: { name: string; text?: string; base64?: string }): Promise<DataState>;
  /** Asks the user for a dataset file (VS Code's dialog); null when the page should use its own file input. */
  pickData: (() => Promise<DataState | null>) | null;
  setData(json: string): Promise<DataState>;
  /** Writes <report>.data.json next to the layout. */
  saveSidecar(): Promise<string>;
  setSettings(s: Partial<Settings>): Promise<Settings>;
  writeClipboard(text: string): Promise<void>;
  readClipboard(): Promise<string>;
  /** Hands context to an AI assistant. Returns what happened, to tell the user. */
  sendToAi: ((text: string, id: string | null) => Promise<string>) | null;
  reports: ((folder?: string) => Promise<{ folder: string; files: ReportFile[]; recent: string[]; sandbox?: boolean }>) | null;
  /** Public sandbox only: puts the sample reports back as they were. */
  reset?: () => Promise<Session>;
  openReport: ((path: string) => Promise<Session>) | null;
  newReport: ((path: string, alPath?: string) => Promise<Session>) | null;
  subscribe(listener: (e: HostEvent) => void): () => void;
}
