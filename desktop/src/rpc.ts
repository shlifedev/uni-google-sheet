import type { ProfileReference } from "./types";
import { invoke } from "@tauri-apps/api/core";
import { listen, type UnlistenFn } from "@tauri-apps/api/event";
import type {
  AppInfo,
  AuthConfig,
  GoogleAccountStatus,
  GoogleOAuthClientConfig,
  Located,
  Preview,
  ProjectState,
  RunResult,
  TableModel,
  HolySheetConfig,
  VerifyReport,
} from "./types";

export class RpcError extends Error {
  constructor(
    public readonly code: number,
    message: string,
  ) {
    super(message);
  }

  static readonly HostUnavailable = -32000;
  static readonly ToolError = 1;
  static readonly Busy = 2;
  static readonly NoProject = 3;
}

async function call<T>(method: string, params: Record<string, unknown> = {}): Promise<T> {
  try {
    return await invoke<T>("rpc", { method, params });
  } catch (error) {
    if (error && typeof error === "object" && "code" in error && "message" in error) {
      throw new RpcError(Number(error.code), String(error.message));
    }
    throw new RpcError(RpcError.HostUnavailable, String(error));
  }
}

export const rpc = {
  info: () => call<AppInfo>("app.info"),
  open: (path: string) => call<ProjectState>("project.open", { path }),
  state: () => call<ProjectState>("project.state"),
  init: (dir: string, sample: boolean, unity?: boolean) => call<ProjectState>("project.init", { dir, sample, unity }),
  close: () => call<ProjectState>("project.close"),
  useProfile: (name: string | null) => call<ProjectState>("profile.use", { name: name === "default" ? null : name }),
  addProfile: (name: string | null, local: boolean, from: string | null) => call<ProjectState>("profile.add", { name, local, from }),
  inheritProfile: (local: boolean, parent: ProfileReference) => call<ProjectState>("profile.inherit", { local, parent }),
  setProfileParent: (name: string, parent: ProfileReference | null) => call<ProjectState>("profile.parent", { name, parent }),
  setProfileOverride: (name: string, path: string, enabled: boolean) => call<ProjectState>("profile.override", { name, path, enabled }),
  renameProfile: (name: string, to: string) => call<ProjectState>("profile.rename", { name, to }),
  removeProfile: (name: string) => call<ProjectState>("profile.remove", { name }),
  saveProfile: (name: string | null, config: HolySheetConfig) => call<ProjectState>("profile.save", { name, config }),
  run: (commit: boolean, offline: boolean, only: string[] = [], refreshGoogle = false) =>
    call<RunResult>("run", { commit, offline, only, refreshGoogle }),
  localCopy: (params: { workbook: string; sheet: string; useLocal: boolean }) => call<RunResult>("source.localCopy", params),
  model: () => call<TableModel>("tables.model"),
  preview: (table: string, sheet?: string | null) => call<Preview>("tables.preview", { table, sheet: sheet ?? null }),
  locateSource: (workbook: string, sheet?: string | null) => call<Located>("source.locate", { workbook, sheet: sheet ?? null }),
  locateProblem: (location: string, workbook?: string, sheet?: string) =>
    call<Located>("problem.locate", { location, workbook: workbook ?? null, sheet: sheet ?? null }),
  toProjectPath: (path: string) => call<{ path: string; inside: boolean }>("path.toProject", { path }),
  importGoogleClient: (input: { clientId: string } | { json: string } | { path: string }) => call<{ client: GoogleOAuthClientConfig }>("googleOAuth.import", input),
  googleAccountStatus: (auth: AuthConfig) => call<GoogleAccountStatus>("googleOAuth.status", { auth }),
  signInGoogle: (auth: AuthConfig) => call<GoogleAccountStatus>("googleOAuth.signIn", { auth }),
  signOutGoogle: (auth: AuthConfig) => call<GoogleAccountStatus>("googleOAuth.signOut", { auth }),
  cancelGoogleSignIn: () => call<Record<string, never>>("googleOAuth.cancel"),
  createKeyPair: (profile: string | null) => call<ProjectState>("signing.createKeyPair", { profile }),
  ignoreKey: (profile: string | null) => call<ProjectState>("signing.ignoreKey", { profile }),
  stopSigning: (profile: string | null) => call<ProjectState>("signing.stop", { profile }),
  verify: (profile: string | null, dataDir?: string) => call<VerifyReport>("signing.verify", { profile, dataDir: dataDir ?? null }),
};

export type HostEvent =
  | { method: "run.started"; params: { commit: boolean; offline: boolean; only: string[]; trigger: string } }
  | { method: "run.finished"; params: RunResult };

export async function onHostEvents(handlers: {
  event: (event: HostEvent) => void;
  restarted: () => void;
}): Promise<UnlistenFn> {
  const unlisten = await Promise.all([
    listen<HostEvent>("holysheet://event", (message) => handlers.event(message.payload)),
    listen("holysheet://host-restarted", () => handlers.restarted()),
  ]);
  return () => unlisten.forEach((stop) => stop());
}
