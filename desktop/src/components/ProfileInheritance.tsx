import { createContext, useContext, type ReactNode } from "react";
import { T } from "../i18n";
import { rpc } from "../rpc";
import { isDescendant, profileKey, profileReference, referenceKey } from "../lib/profiles";
import type { ProfileItem, ProfilesState, ProjectState } from "../types";

export const OverrideContext = createContext<{
  item: ProfileItem;
  toggle: (path: string, enabled: boolean) => void;
} | null>(null);
export const SourcePathContext = createContext<string | null>(null);

export function OverrideField({ field, children }: { field?: string; children: ReactNode }) {
  const context = useContext(OverrideContext);
  const source = useContext(SourcePathContext);
  if (!context?.item.inherited || !field) return children;
  const path = source ? `${source}/${field}` : field;
  const paths = context.item.overrides ?? [];
  if (source && paths.includes("sources")) return children;
  const enabled = paths.includes(path);
  return (
    <div className="override-field">
      <label className="override-toggle" title={T("Enable to keep this value in this profile. Disable to follow the parent.")}>
        <input type="checkbox" checked={enabled} onChange={(event) => context.toggle(path, event.currentTarget.checked)} />
        {T("Override")}
      </label>
      <fieldset disabled={!enabled} className="override-input">{children}</fieldset>
      {!enabled && <span className="faint inherited-note">{T("Inherited")}</span>}
    </div>
  );
}

export function ParentSelector({ item, profiles, manage }: {
  item: ProfileItem;
  profiles: ProfilesState;
  manage: (action: () => Promise<ProjectState>) => void;
}) {
  if (item.name === null) return null;
  const candidates = profiles.items.filter((parent) => !parent.error && (item.local || !parent.local) && !isDescendant(profiles, parent, item));
  const value = item.parent ? referenceKey(item.parent) : "";
  return (
    <div className="profile-parent">
      <label htmlFor="profile-parent">{T("Inherit from")}</label>
      <select id="profile-parent" className="field" value={value} onChange={(event) => {
        const parent = candidates.find((candidate) => profileKey(candidate) === event.currentTarget.value);
        manage(() => rpc.setProfileParent(profileKey(item), parent ? profileReference(parent) : null));
      }}>
        <option value="">{T("Independent (legacy)")}</option>
        {value && !candidates.some((candidate) => profileKey(candidate) === value) && <option value={value}>{value}</option>}
        {candidates.map((parent) => <option key={profileKey(parent)} value={profileKey(parent)}>
          {parent.name ?? T("Default")}{parent.local ? ` (${T("Local")})` : ""}
        </option>)}
      </select>
      {item.inherited && <span className="faint">{T("Unchecked fields follow the parent. Detaching keeps the current settings.")}</span>}
      {item.shadowed && <span className="warning-text">{T("A local profile with this name takes precedence when building.")}</span>}
    </div>
  );
}
