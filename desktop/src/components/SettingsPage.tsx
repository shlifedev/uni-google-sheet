import { useEffect, useRef, useState } from "react";
import { ask, message, open } from "@tauri-apps/plugin-dialog";
import { useApp } from "../store";
import { rpc } from "../rpc";
import { F, T, systemLanguage, type Language } from "../i18n";
import { openTarget, reveal } from "../lib/actions";
import type { Theme } from "../lib/settings";
import { csvBackends, edit, extractGoogleId, formatTabs, headerLayouts, optional, parseTabs } from "../lib/config";
import { canUseProfile, shownProfile } from "../lib/profiles";
import type { AuthType, SourceConfig, SourceState, HolySheetConfig, ProfileItem, ProfilesState, ProjectState, VerifyReport } from "../types";
import { NodeIcon, Chevron, CloseIcon, PlusIcon } from "./Icons";
import { showMenuBelow } from "./Menu";

type Browse = "file" | "folder" | "workbookOrFolder" | "keyFile";

function Row({ label, help, children }: { label: string; help?: string; children: React.ReactNode }) {
  return (
    <div className="form-row" title={help}>
      <label>{label}</label>
      <div className="controls">{children}</div>
    </div>
  );
}

const openSections = new Map<string, boolean>();

function Section({ id, title, help, state, open: initially, children }: { id: string; title: string; help?: string; state?: string; open: boolean; children: React.ReactNode }) {
  const [open, setOpen] = useState(openSections.get(id) ?? initially);
  return (
    <div className="fold">
      <button
        className="fold-head"
        aria-expanded={open}
        title={help}
        onClick={() => {
          openSections.set(id, !open);
          setOpen(!open);
        }}
      >
        <span className={`twisty ${open ? "open" : ""}`}>
          <Chevron />
        </span>
        <span>{title}</span>
        {state && <span className="state">{state}</span>}
      </button>
      {open && <div className="fold-body">{children}</div>}
    </div>
  );
}

function TextField({
  value,
  onCommit,
  password,
  placeholder,
  readOnly,
  mono,
}: {
  value: string;
  onCommit: (value: string) => void;
  password?: boolean;
  placeholder?: string;
  readOnly?: boolean;
  mono?: boolean;
}) {
  const [draft, setDraft] = useState(value);
  useEffect(() => setDraft(value), [value]);
  const commit = () => {
    if (draft !== value) onCommit(draft);
  };
  return (
    <input
      className={`field ${mono ? "mono" : ""}`}
      type={password ? "password" : "text"}
      value={draft}
      readOnly={readOnly}
      placeholder={placeholder}
      spellCheck={false}
      onChange={(event) => setDraft(event.target.value)}
      onBlur={commit}
      onKeyDown={(event) => {
        if (event.key === "Enter") (event.target as HTMLInputElement).blur();
        if (event.key === "Escape") setDraft(value);
      }}
    />
  );
}

function Select({ value, options, onChange }: { value: string; options: { value: string; label: string }[]; onChange: (value: string) => void }) {
  return (
    <select className="field" value={value} onChange={(event) => onChange(event.target.value)}>
      {options.map((option) => (
        <option key={option.value} value={option.value}>
          {option.label}
        </option>
      ))}
    </select>
  );
}

function PathField({ value, onCommit, browse }: { value: string; onCommit: (value: string) => void; browse: Browse }) {
  const pick = async (directory: boolean) => {
    const filters =
      browse === "workbookOrFolder" ? [{ name: "Excel", extensions: ["xlsx"] }] : browse === "keyFile" ? [{ name: "JSON / key", extensions: ["json", "key", "txt"] }] : undefined;
    const picked = await open({ directory, filters });
    if (typeof picked !== "string") return;
    const { path } = await rpc.toProjectPath(picked);
    onCommit(path);
  };
  return (
    <>
      <TextField value={value} onCommit={onCommit} mono />
      {browse === "workbookOrFolder" ? (
        <>
          <button className="button small" onClick={() => void pick(false)}>
            {T("File…")}
          </button>
          <button className="button small" onClick={() => void pick(true)}>
            {T("Folder…")}
          </button>
        </>
      ) : (
        <button className="button small" onClick={() => void pick(browse === "folder")}>
          {T("Browse…")}
        </button>
      )}
    </>
  );
}

function Check({ checked, onChange, label }: { checked: boolean; onChange: (checked: boolean) => void; label?: string }) {
  return (
    <label className="checkbox">
      <input type="checkbox" checked={checked} onChange={(event) => onChange(event.target.checked)} />
      {label}
    </label>
  );
}

export function SettingsPage() {
  const { project, info, running, saveProfile, preferences, setPreferences, setLanguage, applyState, notify, selectedProfile, useProfile } = useApp();
  const [report, setReport] = useState<VerifyReport | null>(null);
  const [profileError, setProfileError] = useState<string | null>(null);
  const [focusName, setFocusName] = useState(false);
  const profiles = project?.profiles;
  const shown = profiles ? shownProfile(profiles, selectedProfile) : null;
  const shownName = shown?.name;

  useEffect(() => {
    setReport(null);
    setProfileError(null);
  }, [shownName]);

  if (!project?.config || !profiles || !shown) return null;
  const config = shown.config;
  const name = shown.name;
  const active = name === profiles.active;
  const canUse = canUseProfile(profiles, name, running);

  const save = (change: (next: HolySheetConfig) => void) => {
    if (config) void saveProfile(name, edit(config, change));
  };

  const manage = async (call: () => Promise<ProjectState>) => {
    setProfileError(null);
    try {
      return await call();
    } catch (failure) {
      setProfileError(failure instanceof Error ? failure.message : String(failure));
      return null;
    }
  };

  const add = async (local: boolean) => {
    const state = await manage(() => rpc.addProfile(null, local, name));
    if (!state) return;
    applyState(state, state.profile);
    setFocusName(true);
  };

  const rename = async (to: string) => {
    if (name === null) return false;
    const state = await manage(() => rpc.renameProfile(name, to));
    if (!state) return false;
    applyState(state, to);
    return true;
  };

  const remove = async () => {
    if (name === null) return;
    const confirmed = await ask(F("Remove the profile '{0}'? Its settings are removed with it.", name), {
      title: "HolySheet",
      okLabel: T("Remove"),
      cancelLabel: T("Cancel"),
    });
    if (!confirmed) return;
    const state = await manage(() => rpc.removeProfile(name));
    if (state) applyState(state, state.profiles?.active ?? null);
  };

  const createKeyPair = async () => {
    try {
      const state = await rpc.createKeyPair(name);
      applyState(state);
      const ignored = state.profiles ? shownProfile(state.profiles, name).keyIgnored : true;
      if (!ignored) {
        const add = await ask(F("The private key was written to {0}. It must not be committed.\n\nAdd it to .gitignore?", fileName(state.privateKeyFile)), {
          title: "HolySheet",
          okLabel: T("Add"),
          cancelLabel: T("Not now"),
        });
        if (add) applyState(await rpc.ignoreKey(name));
      }
    } catch (error) {
      await message(error instanceof Error ? error.message : String(error), { title: "HolySheet", kind: "warning" });
    }
  };

  const verify = async () => {
    try {
      setReport(await rpc.verify(name));
    } catch (error) {
      notify(error instanceof Error ? error.message : String(error));
    }
  };

  const languageNames: { value: Language; label: string }[] = [
    { value: "system", label: F("System ({0})", systemLanguage() === "ko" ? "한국어" : "English") },
    { value: "en", label: "English" },
    { value: "ko", label: "한국어" },
  ];

  return (
    <div className="settings">
      <ProfileList profiles={profiles} shown={shown} onAdd={(local) => void add(local)} />
      <div className="profile-detail">
        <ProfileHeader
          key={name ?? ""}
          item={shown}
          active={active}
          canUse={canUse}
          focus={focusName}
          onFocused={() => setFocusName(false)}
          onRename={rename}
          onUse={() => void useProfile(name)}
          onRemove={() => void remove()}
        />
        {profileError && <div className="error-text selectable profile-error">{profileError}</div>}
        <div className="settings-scroll">
          <div className="settings-inner">
            {project.diagnostics && project.diagnostics.length > 0 && (
              <div className="callout error" style={{ margin: 10 }}>
                {project.diagnostics.map((problem, index) => (
                  <div key={index}>
                    <strong>{problem.location}</strong>: {problem.message} {problem.hint && <span className="muted">({problem.hint})</span>}
                  </div>
                ))}
              </div>
            )}

            {config ? (
              <ProfileSections
                config={config}
                item={shown}
                serializers={info?.serializers ?? ["memorypack", "messagepack"]}
                sepNote={info?.sepAvailable === false ? (info.sepUnavailableReason ?? "") : null}
                report={report}
                save={save}
                onCreateKeyPair={() => void createKeyPair()}
                onStopSigning={async () => applyState(await rpc.stopSigning(name))}
                onIgnoreKey={async () => applyState(await rpc.ignoreKey(name))}
                onVerify={() => void verify()}
              />
            ) : (
              <div className="callout warning selectable" style={{ margin: 10 }}>
                {shown.error}
              </div>
            )}

            <div className="shell-section">
              <Section id="app" title={T("App")} open={true}>
                <div className="panel">
                  <Row label={T("Language")} help={T("The language of this app. Kept for you only.")}>
                    <Select value={preferences.language} options={languageNames} onChange={(value) => setLanguage(value as Language)} />
                  </Row>
                  <Row label={T("Theme")} help={T("The colors of this app. Kept for you only.")}>
                    <Select
                      value={preferences.theme}
                      options={[
                        { value: "dark", label: T("Dark") },
                        { value: "light", label: T("Light") },
                        { value: "system", label: T("Follow the system") },
                      ]}
                      onChange={(value) => setPreferences({ theme: value as Theme })}
                    />
                  </Row>
                  {info && (
                    <Row label={T("Engine")}>
                      <span className="muted selectable">
                        {info.tool} · {info.runtime} · CSV {info.csvBackends.join(", ")}
                      </span>
                    </Row>
                  )}
                </div>
              </Section>
            </div>

            <div className="settings-foot">
              <button className="button" onClick={() => project.configPath && void openTarget(project.configPath)}>
                {T("Open holysheet.json")}
              </button>
              <button className="button" onClick={() => project.configPath && void reveal(project.configPath)}>
                {T("Reveal")}
              </button>
            </div>
          </div>
        </div>
      </div>
    </div>
  );
}

function fileName(path: string | undefined): string {
  return (path ?? "").split(/[/\\]/).pop() ?? "";
}

function ProfileList({ profiles, shown, onAdd }: { profiles: ProfilesState; shown: ProfileItem; onAdd: (local: boolean) => void }) {
  const { selectProfile, useProfile, running } = useApp();
  const addMenu = (element: HTMLElement) =>
    showMenuBelow(element, [
      { label: T("Shared (holysheet.json)"), action: () => onAdd(false) },
      { label: T("Local (not in git)"), action: () => onAdd(true) },
    ]);
  const move = (offset: number) => {
    const index = profiles.items.findIndex((item) => item.name === shown.name);
    const next = profiles.items[Math.max(0, Math.min(profiles.items.length - 1, index + offset))];
    if (next) selectProfile(next.name);
  };

  return (
    <div className="profile-pane">
      <div className="profile-pane-head">
        <span className="title" title={T("A profile is a whole set of settings. Builds read the one picked in the toolbar.")}>
          {T("Profiles")}
        </span>
        <button
          className="icon-button"
          aria-label={T("Add profile")}
          title={T("A new profile starts as a copy of the selected one.")}
          onClick={(event) => addMenu(event.currentTarget)}
        >
          <PlusIcon />
        </button>
      </div>
      <div
        className="profile-list"
        role="listbox"
        tabIndex={0}
        onKeyDown={(event) => {
          if (event.key !== "ArrowDown" && event.key !== "ArrowUp") return;
          event.preventDefault();
          move(event.key === "ArrowDown" ? 1 : -1);
        }}
      >
        {profiles.items.map((item) => (
          <div
            key={item.name ?? ""}
            role="option"
            aria-selected={item.name === shown.name}
            className={`profile-row ${item.name === shown.name ? "selected" : ""}`}
            title={T("Double-click to use this profile.")}
            onClick={() => selectProfile(item.name)}
            onDoubleClick={() => {
              if (canUseProfile(profiles, item.name, running)) void useProfile(item.name);
            }}
          >
            <span className="name ellipsis">{item.name ?? T("Default")}</span>
            {item.local && <span className="badge" title={T("Kept in .holysheet/local, which git ignores. Only this checkout has it.")}>{T("Local")}</span>}
            {item.name === profiles.active && <span className="badge accent">{T("Active")}</span>}
          </div>
        ))}
      </div>
    </div>
  );
}

function ProfileHeader({
  item,
  active,
  canUse,
  focus,
  onFocused,
  onRename,
  onUse,
  onRemove,
}: {
  item: ProfileItem;
  active: boolean;
  canUse: boolean;
  focus: boolean;
  onFocused: () => void;
  onRename: (to: string) => Promise<boolean>;
  onUse: () => void;
  onRemove: () => void;
}) {
  return (
    <div className="profile-head">
      {item.name === null ? (
        <div className="profile-title stacked">
          <span className="name">{T("Default")}</span>
          <span className="note faint">{T("The top level of holysheet.json. It is always there.")}</span>
        </div>
      ) : (
        <div className="profile-title">
          <NameField name={item.name} focus={focus} onFocused={onFocused} onRename={onRename} />
          <span
            className="badge"
            title={item.local ? T("Kept in .holysheet/local, which git ignores. Only this checkout has it.") : T("Kept in holysheet.json. Everyone who gets the project has it.")}
          >
            {item.local ? T("Local") : T("Shared")}
          </span>
          {active && <span className="badge accent">{T("Active")}</span>}
        </div>
      )}
      <button className="button" title={T("Builds read this profile from now on.")} disabled={!canUse} onClick={onUse}>
        {T("Use this profile")}
      </button>
      {item.name !== null && (
        <button className="button" title={T("Remove this profile")} onClick={onRemove}>
          {T("Remove")}
        </button>
      )}
    </div>
  );
}

function NameField({ name, focus, onFocused, onRename }: { name: string; focus: boolean; onFocused: () => void; onRename: (to: string) => Promise<boolean> }) {
  const [draft, setDraft] = useState(name);
  const input = useRef<HTMLInputElement>(null);
  useEffect(() => setDraft(name), [name]);
  useEffect(() => {
    if (!focus) return;
    input.current?.focus();
    input.current?.select();
    onFocused();
  }, [focus, onFocused]);

  const commit = async () => {
    const next = draft.trim();
    if (next === name || !(await onRename(next))) setDraft(name);
  };

  return (
    <input
      ref={input}
      className="field name-field"
      title={T("Profile name")}
      value={draft}
      spellCheck={false}
      onChange={(event) => setDraft(event.target.value)}
      onBlur={() => void commit()}
      onKeyDown={(event) => {
        if (event.key === "Enter") event.currentTarget.blur();
        if (event.key === "Escape") setDraft(name);
      }}
    />
  );
}

function ProfileSections({
  config,
  item,
  serializers,
  sepNote,
  report,
  save,
  onCreateKeyPair,
  onStopSigning,
  onIgnoreKey,
  onVerify,
}: {
  config: HolySheetConfig;
  item: ProfileItem;
  serializers: string[];
  sepNote: string | null;
  report: VerifyReport | null;
  save: (change: (next: HolySheetConfig) => void) => void;
  onCreateKeyPair: () => void;
  onStopSigning: () => void;
  onIgnoreKey: () => void;
  onVerify: () => void;
}) {
  const signed = !!config.signing?.publicKey;
  const header = config.sheet.header.join(", ");
  const layouts = headerLayouts.map((layout) => layout.label);
  if (!layouts.includes(header)) layouts.push(header);

  return (
    <>
      <Section id="sources" title={T("Sources")} open={true}>
        <SourceEditor sources={config.sources} states={item.sources} onEdit={(change) => save((next) => change(next.sources))} />
      </Section>

      <Section id="output" title={T("Output")} open={true}>
        <div className="panel">
          <Row label={T("Code")} help={T("Generated .g.cs files. Keep it under Assets so Unity compiles them.")}>
            <PathField value={config.output.code} browse="folder" onCommit={(value) => save((next) => (next.output.code = value))} />
          </Row>
          <Row label={T("Data")} help={T(".bytes files and the manifest. Under StreamingAssets they stay plain files that can be watched and patched.")}>
            <PathField value={config.output.data} browse="folder" onCommit={(value) => save((next) => (next.output.data = value))} />
          </Row>
          <Row label={T("Transformed CSV")} help={T("Optional. Each table as CSV after the sheet rules, for review.")}>
            <PathField value={config.output.csv ?? ""} browse="folder" onCommit={(value) => save((next) => (next.output.csv = optional(value)))} />
          </Row>
          <Row label={T("Write schema file")} help={T("tables.schema.json next to the data, for tools without generated code.")}>
            <Check checked={config.output.schema} onChange={(value) => save((next) => (next.output.schema = value))} />
          </Row>
          <Row label={T("Namespace")}>
            <TextField value={config.codegen.namespace} onCommit={(value) => save((next) => (next.codegen.namespace = value))} mono />
          </Row>
          <Row label={T("Tables class")} help={T("The class that holds every table: Load, LoadAsync, Watch.")}>
            <TextField value={config.codegen.tablesClass} onCommit={(value) => save((next) => (next.codegen.tablesClass = value))} mono />
          </Row>
          <Row label={T("Serializer")} help={T("memorypack: fastest to load, C# only.\nmessagepack: readable from other languages.")}>
            <Select
              value={config.codegen.serializer}
              options={serializers.map((name) => ({ value: name, label: name }))}
              onChange={(value) => save((next) => (next.codegen.serializer = value))}
            />
          </Row>
        </div>
      </Section>

      <Section id="build" title={T("Sheet and build options")} open={false}>
        <div className="panel">
          <Row label={T("Header rows")} help={T("What the header rows of a table sheet hold, top to bottom. Data starts on the next row.")}>
            <Select
              value={header}
              options={layouts.map((label) => ({ value: label, label }))}
              onChange={(value) => {
                const layout = headerLayouts.find((entry) => entry.label === value);
                if (layout) save((next) => (next.sheet.header = [...layout.rows]));
              }}
            />
          </Row>
          <Row label={T("Array separator")} help={T("Separates array elements in one cell. [a, b] is accepted too.")}>
            <div style={{ width: 60 }}>
              <TextField
                value={config.sheet.arraySeparator}
                onCommit={(value) => value.length > 0 && save((next) => (next.sheet.arraySeparator = value[0]))}
                mono
              />
            </div>
          </Row>
          <Row label={T("CSV reader")} help={sepNote ?? T("auto and builtin use the built-in reader; sep uses Sep. Same results.")}>
            <Select
              value={config.csv?.backend ?? "auto"}
              options={csvBackends.map((name) => ({ value: name, label: name }))}
              onChange={(value) => save((next) => (next.csv = { backend: value }))}
            />
          </Row>
          <Row label={T("Parallel")} help={T("Convert and encode tables on several threads. The output is the same either way.")}>
            <Check checked={config.build?.parallel ?? true} onChange={(value) => save((next) => (next.build = { ...next.build, parallel: value }))} />
          </Row>
          <Row label={T("Build label")} help={T("Optional text written to the manifest, such as a version.")}>
            <TextField value={config.build?.label ?? ""} onCommit={(value) => save((next) => (next.build = { ...next.build, label: optional(value) }))} />
          </Row>
        </div>
      </Section>

      <Section id="signing" title={signed ? T("Signing (signed builds)") : T("Signing (unsigned builds)")} open={false}>
        <div className="panel">
          {signed && (
            <Row label={T("Public key")} help={T("Baked into the generated code. Safe to ship.")}>
              <TextField value={config.signing?.publicKey ?? ""} onCommit={() => undefined} readOnly mono />
            </Row>
          )}
          <Row label={T("Private key file")} help={T("Signs the manifest. Keep it out of version control.")}>
            <PathField
              value={config.signing?.privateKeyFile ?? ""}
              browse="file"
              onCommit={(value) => save((next) => (next.signing = { ...next.signing, privateKeyFile: optional(value) }))}
            />
          </Row>
          {signed && config.signing?.privateKeyFile && !item.keyFileExists && (
            <div className="form-row">
              <span />
              <span className="warning-text">{T("The private key file is not there; builds cannot sign until it is.")}</span>
            </div>
          )}
          {signed && item.keyFileExists && !item.keyIgnored && (
            <div className="form-row">
              <span />
              <div className="row">
                <span className="warning-text">{T("The private key is not in .gitignore.")}</span>
                <button className="button small" onClick={onIgnoreKey}>
                  {T("Add to .gitignore")}
                </button>
              </div>
            </div>
          )}
          <Row label={T("Private key variable")} help={T("Environment variable with the private key text, for CI. Wins over the file.")}>
            <TextField
              value={config.signing?.privateKeyEnv ?? ""}
              onCommit={(value) => save((next) => (next.signing = { ...next.signing, privateKeyEnv: optional(value) }))}
              mono
            />
          </Row>
          <div className="form-row">
            <span />
            <div className="row">
              {signed ? (
                <button className="button" onClick={onStopSigning}>
                  {T("Stop signing")}
                </button>
              ) : (
                <button className="button" onClick={onCreateKeyPair}>
                  {T("Create key pair")}
                </button>
              )}
              <button className="button" title={T("Check every data file against the manifest, and the signature if there is one.")} onClick={onVerify}>
                {T("Verify data folder")}
              </button>
            </div>
          </div>
          {report && <VerifyResult report={report} />}
        </div>
      </Section>
    </>
  );
}

function addSourceMenu(element: HTMLElement, add: (source: SourceConfig) => void) {
  showMenuBelow(element, [
    { label: T("Excel workbook"), action: () => add({ type: "xlsx", path: "Sheets" }) },
    { label: T("CSV folder"), action: () => add({ type: "csv", path: "Sheets/Csv" }) },
    { label: "Google Sheets", action: () => add({ type: "google", spreadsheetId: "", auth: { type: "public" } }) },
    { label: T("Google Drive folder"), action: () => add({ type: "googleFolder", folderId: "", auth: { type: "apiKey" } }) },
  ]);
}

function SourceEditor({
  sources,
  states,
  onEdit,
}: {
  sources: SourceConfig[];
  states: SourceState[];
  onEdit: (change: (list: SourceConfig[]) => void) => void;
}) {
  return (
    <>
      {sources.map((source, index) => (
        <SourceCard
          key={index}
          source={source}
          state={states[index]}
          onChange={(change) => onEdit((list) => change(list[index]))}
          onRemove={() => onEdit((list) => void list.splice(index, 1))}
        />
      ))}
      {sources.length === 0 && <div className="warning-text profile-warning">{T("This profile has no source. A build that reads it fails.")}</div>}
      <button className="button" onClick={(event) => addSourceMenu(event.currentTarget, (source) => onEdit((list) => void list.push(source)))}>
        <PlusIcon /> {T("Add source")}
      </button>
    </>
  );
}

function VerifyResult({ report }: { report: VerifyReport }) {
  const lines = report.success
    ? [F(report.signature === "valid" ? "{0} files match the manifest; the signature is valid." : "{0} files match the manifest.", report.tables)]
    : report.problems;
  return (
    <div style={{ borderTop: "1px solid var(--border)" }}>
      <pre className={`report selectable ${report.success ? "ok" : "bad"}`}>{lines.join("\n")}</pre>
      <div className="faint mono" style={{ padding: "0 14px 10px" }}>
        {report.directory} · {T("signature")}: {report.signature}
      </div>
    </div>
  );
}

const authTypes: AuthType[] = ["public", "apiKey", "serviceAccount", "accessToken", "custom", "command"];

function authName(type: AuthType): string {
  switch (type) {
    case "public":
      return T("Public link");
    case "apiKey":
      return T("API key");
    case "serviceAccount":
      return T("Service account");
    case "accessToken":
      return T("Access token");
    case "custom":
      return T("Custom provider");
    case "command":
      return T("Command");
  }
}

function SourceCard({
  source,
  state,
  onChange,
  onRemove,
}: {
  source: SourceConfig;
  state: SourceState | undefined;
  onChange: (change: (source: SourceConfig) => void) => void;
  onRemove: () => void;
}) {
  const { notify } = useApp();
  const remote = source.type === "google" || source.type === "googleFolder";
  const folder = source.type === "googleFolder";
  const auth = source.auth ?? { type: "public" as AuthType };
  const setAuth = (change: (auth: NonNullable<SourceConfig["auth"]>) => void) =>
    onChange((next) => {
      next.auth = { ...(next.auth ?? { type: "public" }) };
      change(next.auth);
    });

  const title = source.type === "google" ? "Google Sheets" : folder ? T("Google Drive folder") : source.type === "csv" ? T("CSV folder") : T("Excel workbook");
  const icon = source.type === "google" ? "sheets" : folder ? "drive" : source.type === "csv" ? "folder" : "excel";
  const summary = source.type === "google" ? (source.name ?? source.spreadsheetId) : folder ? (source.name ?? source.folderId) : source.path;

  return (
    <div className="source-card">
      <div className="head">
        <NodeIcon name={icon} />
        <span className="title">{title}</span>
        <span className="faint ellipsis fill mono">{summary}</span>
        {state?.link && (
          <button className="button small ghost" onClick={() => void openTarget(state.link!)}>
            {T("Open")}
          </button>
        )}
        <button className="icon-button" title={T("Remove this source")} onClick={onRemove}>
          <CloseIcon />
        </button>
      </div>

      {!remote && (
        <>
          <Row
            label={source.type === "csv" ? T("Folder") : T("File or folder")}
            help={source.type === "csv" ? T("A folder of .csv files. Each file is a sheet.") : T("An .xlsx file, or a folder whose .xlsx files are all read.")}
          >
            <PathField
              value={source.path ?? ""}
              browse={source.type === "csv" ? "folder" : "workbookOrFolder"}
              onCommit={(value) => onChange((next) => (next.path = value))}
            />
          </Row>
          {state && !state.exists && (
            <div className="form-row">
              <span />
              <span className="warning-text selectable">
                {T("Not found: ")}
                {state.resolved}
              </span>
            </div>
          )}
        </>
      )}

      {remote && (
        <>
          {folder ? (
            <Row
              label={T("Folder")}
              help={T(
                "The id from drive.google.com/drive/folders/<id>, or paste the whole URL. Every Google spreadsheet and .xlsx file directly in the folder is read; names starting with # are skipped.",
              )}
            >
              <TextField value={source.folderId ?? ""} onCommit={(value) => onChange((next) => (next.folderId = extractGoogleId(value)))} mono />
            </Row>
          ) : (
            <Row label={T("Spreadsheet")} help={T("The id from the URL, or paste the whole URL.")}>
              <TextField value={source.spreadsheetId ?? ""} onCommit={(value) => onChange((next) => (next.spreadsheetId = extractGoogleId(value)))} mono />
            </Row>
          )}
          <Row
            label={T("Access")}
            help={T("Public link and API key read spreadsheets shared as 'anyone with the link'. A service account reads private ones shared with its e-mail.")}
          >
            <Select
              value={auth.type}
              options={authTypes.map((type) => ({ value: type, label: authName(type) }))}
              onChange={(value) => setAuth((next) => (next.type = value as AuthType))}
            />
          </Row>
          {auth.type === "apiKey" && (
            <>
              <Row label={T("Key variable")} help={T("Environment variable that holds the API key.")}>
                <TextField value={auth.apiKeyEnv ?? ""} onCommit={(value) => setAuth((next) => (next.apiKeyEnv = optional(value)))} mono />
              </Row>
              <Row label={T("Key")} help={T("Or the key itself. Saved to holysheet.json as plain text.")}>
                <TextField value={auth.apiKey ?? ""} onCommit={(value) => setAuth((next) => (next.apiKey = optional(value)))} password />
              </Row>
            </>
          )}
          {auth.type === "serviceAccount" && (
            <Row label={T("Key file")} help={T("The service account's JSON key. Keep it out of version control.")}>
              <PathField value={auth.keyFile ?? ""} browse="keyFile" onCommit={(value) => setAuth((next) => (next.keyFile = optional(value)))} />
            </Row>
          )}
          {auth.type === "accessToken" && (
            <Row label={T("Token variable")} help={T("Environment variable that holds an OAuth access token.")}>
              <TextField value={auth.accessTokenEnv ?? ""} onCommit={(value) => setAuth((next) => (next.accessTokenEnv = optional(value)))} mono />
            </Row>
          )}
          {auth.type === "command" && (
            <Row
              label={T("Command")}
              help={T(
                "Runs in the project folder; what it prints is used: an access token, JSON with access_token, or a service account's JSON key. Works in the CLI and CI too.",
              )}
            >
              <TextField value={auth.command ?? ""} onCommit={(value) => setAuth((next) => (next.command = optional(value)))} mono />
            </Row>
          )}
          {auth.type === "custom" && (
            <>
              <Row label={T("Provider")}>
                <TextField value={auth.provider ?? ""} onCommit={(value) => setAuth((next) => (next.provider = optional(value)))} mono />
              </Row>
              <div className="form-row">
                <span />
                <span className="warning-text">
                  {T("Custom providers are classes in a Unity project and run only in the Unity editor. Here, use \"command\" or build the snapshot with the CLI --offline option.")}
                </span>
              </div>
            </>
          )}
          {folder && auth.type === "public" && (
            <div className="form-row">
              <span />
              <span className="warning-text">
                {T("Google lists a folder only through the Drive API: choose an API key (for a link-shared folder), a service account or an access token.")}
              </span>
            </div>
          )}
          {!folder && (
            <Row label={T("Tabs")} help={T("Optional. Name:gid pairs, e.g. Item:0, Monster:123456. Empty reads every tab.")}>
              <TextField
                value={formatTabs(source.sheets)}
                onCommit={(value) => {
                  const parsed = parseTabs(value);
                  if (parsed === null) {
                    notify(T("Tabs must be Name:gid pairs separated by commas, e.g. Item:0, Monster:123456."));
                    return;
                  }
                  onChange((next) => (next.sheets = parsed.length > 0 ? parsed : undefined));
                }}
                mono
              />
            </Row>
          )}
          <Row
            label={T("Snapshot folder")}
            help={
              folder
                ? T("Optional. Each workbook is saved here as a folder of CSV, for diffs and offline builds.")
                : T("Optional. The fetched CSV is saved here, for diffs and offline builds.")
            }
          >
            <PathField value={source.snapshot ?? ""} browse="folder" onCommit={(value) => onChange((next) => (next.snapshot = optional(value)))} />
          </Row>
        </>
      )}
    </div>
  );
}
