export type Severity = "error" | "warning";

export interface Diagnostic {
  severity: Severity;
  location: string;
  message: string;
  hint: string;
  text: string;
  workbook?: string;
  sheet?: string;
  cell?: string;
  row?: number;
  column?: number;
}

export type RunStatus = "failed" | "errors" | "checked" | "built" | "upToDate";

export interface RunResult {
  status: RunStatus;
  success: boolean;
  committed: boolean;
  failure: string | null;
  summary: string;
  errors: number;
  warnings: number;
  tables: number;
  rows: number;
  enums: number;
  partial: boolean;
  only: string | null;
  refreshed: string[];
  csvBackend: string;
  readMs: number;
  buildMs: number;
  written: string[];
  deleted: string[];
  unchanged: number;
  finishedAt: string;
  diagnostics: Diagnostic[];
  trigger?: "user";
}

export interface AppInfo {
  tool: string;
  runtime: string;
  os: string;
  csvBackends: string[];
  csvDefault: string;
  sepAvailable: boolean;
  sepUnavailableReason: string | null;
  serializers: string[];
}

export type SourceType = "xlsx" | "csv" | "google" | "googleFolder";
export type AuthType = "public" | "apiKey" | "serviceAccount" | "accessToken" | "custom" | "command" | "oauth";

export interface GoogleOAuthClientConfig {
  installed: {
    client_id: string;
    client_secret?: string;
    project_id?: string;
    auth_uri?: string;
    token_uri?: string;
    auth_provider_x509_cert_url?: string;
    redirect_uris?: string[];
  };
}

export interface GoogleAccountStatus {
  clientId: string;
  account: string | null;
  signedIn: boolean;
  canWrite: boolean;
}

export interface AuthConfig {
  type: AuthType;
  apiKey?: string;
  apiKeyEnv?: string;
  keyFile?: string;
  accessTokenEnv?: string;
  provider?: string;
  command?: string;
  oauthClient?: GoogleOAuthClientConfig;
  oauthClientFile?: string;
  oauthWriteAccess?: boolean;
}

export interface SheetRef {
  name: string;
  gid: number;
}

export interface SourceConfig {
  id?: string;
  type: SourceType;
  path?: string;
  spreadsheetId?: string;
  folderId?: string;
  name?: string;
  auth?: AuthConfig;
  sheets?: SheetRef[];
  snapshot?: string;
}

export interface HolySheetConfig {
  sources: SourceConfig[];
  output: { code: string; data: string; csv?: string; schema: boolean; manifestFile?: string };
  codegen: { namespace: string; tablesClass: string; serializer: string };
  sheet: { header: string[]; arraySeparator: string };
  csv?: { backend: string };
  signing?: { publicKey?: string; privateKeyFile?: string; privateKeyEnv?: string };
  build?: { label?: string; parallel?: boolean; cache?: string; validators?: string[] };
  [key: string]: unknown;
}

export interface SourceState {
  resolved: string | null;
  exists: boolean;
  link: string | null;
  snapshotResolved: string | null;
}

export type ProfileReference = { scope: "default" } | { scope: "shared" | "local"; name: string };

export interface ProfileItem {
  key?: string;
  parent?: ProfileReference | null;
  inherited?: boolean;
  overrides?: string[];
  shadowed?: boolean;
  name: string | null;
  local: boolean;
  error: string | null;
  config: HolySheetConfig | null;
  sources: SourceState[];
  keyFileExists: boolean;
  keyIgnored: boolean;
}

export interface ProfilesState {
  activeKey?: string;
  active: string | null;
  selectedBy: "none" | "localFile" | "configDefault" | "environment";
  error: string | null;
  items: ProfileItem[];
}

export interface ProjectState {
  dir: string | null;
  configPath: string | null;
  hasConfig: boolean;
  canPreviewOffline?: boolean;
  profiles?: ProfilesState | null;
  config: HolySheetConfig | null;
  configError: string | null;
  unityProject: boolean;
  sources: SourceState[];
  keyFileExists: boolean;
  keyIgnored: boolean;
  running: boolean;
  lastRun: RunResult | null;
  diagnostics?: Diagnostic[];
  privateKeyFile?: string;
  profile?: string;
}

export type SheetRole = "defines" | "rows" | "columns";

export interface TableInfo {
  name: string;
  kind: "table" | "config";
  location: string;
  workbook: string;
  rows: number;
  columns: number;
  sheets: { workbook: string; sheet: string; role: SheetRole }[];
}

export interface EnumMember {
  name: string;
  value: number;
  display: string;
  comment: string;
}

export interface EnumInfo {
  name: string;
  underlying: string;
  isFlags: boolean;
  comment: string;
  workbook: string;
  sheet: string;
  mapping: boolean;
  members: EnumMember[];
}

export interface WorkbookInfo {
  name: string;
  type: SourceType | null;
  source: string;
  link: string | null;
}

export interface GoogleTab {
  workbook: string;
  sheet: string;
  localCopyUtc: string | null;
  localPath: string | null;
}

export interface TableModel {
  googleTabs?: GoogleTab[];
  workbooks: WorkbookInfo[];
  tables: TableInfo[];
  enums: EnumInfo[];
}

export type TypeClass = "" | "int" | "float" | "bool" | "date" | "enum" | "ref" | "mapping";
export type SortKind = "text" | "number" | "bool";

export interface PreviewColumn {
  name: string;
  type: string;
  comment: string;
  sheet: string;
  letter: string;
  typeClass: TypeClass;
  isArray: boolean;
  sortKind: SortKind;
  number: boolean;
  key: boolean;
}

export interface PreviewRow {
  label: string;
  sheet: string;
  row: number;
  cells: string[];
}

export interface Preview {
  table: string;
  sheet: string | null;
  kind: "table" | "config";
  workbook: string;
  location: string;
  definingSheet: string;
  keyColumn: number;
  columns: PreviewColumn[];
  rows: PreviewRow[];
}

export interface Located {
  target: string | null;
  isUrl: boolean;
  isFolder: boolean;
}

export interface VerifyReport {
  success: boolean;
  directory: string;
  signature: string;
  tables: number;
  content: string | null;
  problems: string[];
}
