import { useApp } from "../store";
import { useSelectionBuild } from "../selection";
import { Count, F, T } from "../i18n";
import { shortcut } from "../lib/actions";
import { showMenuBelow } from "./Menu";
import { Chevron, MenuIcon } from "./Icons";
import { showSettingsSection } from "./SettingsPage";
import { open } from "@tauri-apps/plugin-dialog";
import type { RunResult } from "../types";

export function statusText(run: RunResult | null, running: boolean): { text: string; tone: "ok" | "bad" | "busy" | "idle" } {
  if (running) return { text: T("Running"), tone: "busy" };
  if (!run) return { text: T("Not read yet"), tone: "idle" };
  if (run.status === "failed") return { text: T("Failed"), tone: "bad" };
  if (run.status === "errors") return { text: T("Failed") + " · " + Count(run.errors, "error"), tone: "bad" };

  const label = run.status === "checked" ? T("Checked") : run.status === "built" ? T("Built") : T("Up to date");
  const parts = [label];
  if (run.partial) parts.push(Count(run.refreshed.length, "sheet"));
  parts.push(Count(run.tables, "table"));
  if (run.warnings > 0) parts.push(Count(run.warnings, "warning"));
  return { text: parts.join(" · "), tone: "ok" };
}

export function Toolbar() {
  const { project, running, run, page, preferences, setPage, startRun, setProblemsOpen, closeProject, openProject, reload, useProfile } =
    useApp();
  const selection = useSelectionBuild();
  const hasConfig = !!project?.config;
  const status = statusText(run, running);
  const dir = project?.dir ?? "";
  const name = dir.split(/[/\\]/).filter(Boolean).pop() ?? "";
  const configName = project?.configPath?.split(/[/\\]/).pop() ?? "";

  const projectMenu = (element: HTMLElement) =>
    showMenuBelow(element, [
      {
        label: T("Open folder…"),
        action: async () => {
          const picked = await open({ directory: true });
          if (typeof picked === "string") await openProject(picked);
        },
      },
      {
        label: T("Open config file…"),
        action: async () => {
          const picked = await open({ filters: [{ name: "holysheet.json", extensions: ["json"] }] });
          if (typeof picked === "string") await openProject(picked);
        },
      },
      { label: T("Reload"), hint: `${shortcut("R")} / F5`, disabled: running, action: () => void reload() },
      ...(preferences.recent.filter((path) => path !== project?.configPath).length > 0
        ? [{ separator: true as const }, { heading: T("Recent") }]
        : []),
      ...preferences.recent
        .filter((path) => path !== project?.configPath)
        .slice(0, 6)
        .map((path) => ({ label: path.split(/[/\\]/).slice(-2).join("/"), action: () => void openProject(path) })),
      { separator: true },
      { label: T("Close project"), action: () => void closeProject() },
    ]);

  const profiles = project?.profiles;
  const fixed = profiles?.selectedBy === "environment";
  const profileMenu = (element: HTMLElement) => {
    if (!profiles) return;
    showMenuBelow(element, [
      { label: T("Default sources"), checked: profiles.active === null, disabled: fixed, action: () => void useProfile(null) },
      ...profiles.items.map((item) => ({
        label: item.name,
        checked: item.name === profiles.active,
        disabled: fixed,
        action: () => void useProfile(item.name),
      })),
      { separator: true },
      {
        label: T("Manage profiles…"),
        action: () => {
          showSettingsSection("profiles");
          setPage("settings");
        },
      },
    ]);
  };

  return (
    <div className="toolbar">
      <div className="project" title={project?.configPath ?? ""}>
        <span className="name ellipsis">{name}</span>
        <span className="path ellipsis">{configName}</span>
      </div>
      <button className="icon-button" title={T("Project")} onClick={(event) => projectMenu(event.currentTarget)}>
        <MenuIcon />
      </button>
      <div className="divider" />
      <div className="segmented" role="tablist">
        <button className={page === "tables" ? "on" : ""} onClick={() => setPage("tables")} role="tab">
          {T("Tables")}
        </button>
        <button className={page === "settings" ? "on" : ""} onClick={() => setPage("settings")} role="tab">
          {T("Settings")}
        </button>
      </div>
      {profiles && (profiles.items.length > 0 || profiles.error) ? (
        <button
          className={`button profile-menu ${profiles.error ? "bad" : ""}`}
          title={fixed ? T("HOLYSHEET_PROFILE picks the profile. Unset it to pick here.") : (profiles.error ?? T("Pick the profile whose sources builds read."))}
          disabled={running}
          onClick={(event) => profileMenu(event.currentTarget)}
        >
          <span className="ellipsis">{profiles.active ?? T("Default sources")}</span>
          <span className="caret">
            <Chevron />
          </span>
        </button>
      ) : null}
      <button
        className={`status ${status.tone}`}
        style={{ border: "none", background: "transparent" }}
        title={run?.summary ?? ""}
        onClick={() => {
          setPage("tables");
          setProblemsOpen(true);
        }}
      >
        <span className="dot" />
        <span className="ellipsis">{status.text}</span>
      </button>
      <div className="fill" />
      <button
        className="button"
        title={T("Read and validate the sheets. Writes nothing.") + ` (${shortcut("B", true)})`}
        disabled={!hasConfig || running}
        onClick={() => void startRun(false)}
      >
        {T("Check")}
      </button>
      <button
        className="button primary"
        title={T("Write generated code and data.") + ` (${shortcut("B")})`}
        disabled={!hasConfig || running}
        onClick={() => void startRun(true)}
      >
        {T("Build all")}
      </button>
      {page === "tables" && !selection.empty && (
        <button
          className="button"
          title={selection.buildTooltip + "\n\n" + selection.label}
          disabled={!hasConfig || running}
          onClick={() => void startRun(true, selection.only)}
        >
          {F("Build selection ({0})", selection.count)}
        </button>
      )}
    </div>
  );
}
