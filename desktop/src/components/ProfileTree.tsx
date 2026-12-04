import { useEffect, useState } from "react";
import { T } from "../i18n";
import { useApp } from "../store";
import { activeProfileKey, canUseProfile, profileKey, profileTree, referenceKey } from "../lib/profiles";
import type { ProfileItem, ProfilesState } from "../types";
import { Chevron, PlusIcon } from "./Icons";
import { showMenuBelow } from "./Menu";

export function ProfileTree({ profiles, shown, onAdd }: { profiles: ProfilesState; shown: ProfileItem; onAdd: (local: boolean, inherit: boolean) => void }) {
  const { selectProfile, useProfile, running } = useApp();
  const [collapsed, setCollapsed] = useState<Set<string>>(new Set());
  const rows = profileTree(profiles, collapsed);
  const selectedKey = profileKey(shown);
  useEffect(() => {
    setCollapsed((previous) => {
      const next = new Set(previous);
      const visited = new Set<string>();
      let item = profiles.items.find((entry) => profileKey(entry) === selectedKey);
      while (item?.parent) {
        const key = referenceKey(item.parent);
        if (visited.has(key)) break;
        visited.add(key);
        next.delete(key);
        item = profiles.items.find((entry) => profileKey(entry) === key);
      }
      next.delete("default");
      return next;
    });
  }, [selectedKey]);
  const toggle = (key: string) => setCollapsed((previous) => {
    const next = new Set(previous);
    if (next.has(key)) next.delete(key); else next.add(key);
    return next;
  });
  return (
    <div className="profile-pane">
      <div className="profile-pane-head">
        <span className="title">{T("Profiles")}</span>
        <button className="icon-button" aria-label={T("Add profile")} onClick={(event) => showMenuBelow(event.currentTarget, [
          { label: T("Copy · Shared"), action: () => onAdd(false, false) },
          { label: T("Copy · Local"), action: () => onAdd(true, false) },
          ...(!shown.local ? [{ label: T("Inherit · Shared"), action: () => onAdd(false, true) }] : []),
          { label: T("Inherit · Local"), action: () => onAdd(true, true) },
        ])}><PlusIcon /></button>
      </div>
      <div className="profile-list" role="tree" aria-label={T("Profiles")} tabIndex={0} onKeyDown={(event) => {
        const index = rows.findIndex((row) => profileKey(row.item) === selectedKey);
        const row = rows[index];
        if (!row) return;
        if (event.key === "ArrowDown" || event.key === "ArrowUp") {
          event.preventDefault();
          const next = rows[Math.max(0, Math.min(rows.length - 1, index + (event.key === "ArrowDown" ? 1 : -1)))];
          if (next) selectProfile(next.item.name === null ? null : profileKey(next.item));
        } else if (event.key === "ArrowRight") {
          event.preventDefault();
          if (row.hasChildren && collapsed.has(selectedKey)) toggle(selectedKey);
          else if (row.hasChildren && rows[index + 1]) selectProfile(profileKey(rows[index + 1].item));
        } else if (event.key === "ArrowLeft") {
          event.preventDefault();
          if (row.hasChildren && !collapsed.has(selectedKey)) toggle(selectedKey);
          else selectProfile(row.item.parent ? referenceKey(row.item.parent) : null);
        } else if (event.key === "Enter" && canUseProfile(profiles, selectedKey, running)) void useProfile(selectedKey);
      }}>
        {rows.map(({ item, depth, hasChildren }) => {
          const key = profileKey(item);
          return <div key={key} role="treeitem" aria-level={depth + 1} aria-expanded={hasChildren ? !collapsed.has(key) : undefined}
            aria-selected={key === selectedKey} className={`profile-row ${key === selectedKey ? "selected" : ""}`}
            style={{ paddingLeft: 8 + depth * 14 }} title={item.error ?? T("Double-click to use this profile.")}
            onClick={() => selectProfile(item.name === null ? null : key)}
            onDoubleClick={() => { if (canUseProfile(profiles, key, running)) void useProfile(key); }}>
            <button className={`profile-twisty ${!collapsed.has(key) ? "open" : ""}`} tabIndex={-1}
              aria-label={collapsed.has(key) ? T("Expand") : T("Collapse")} style={{ visibility: hasChildren ? "visible" : "hidden" }}
              onClick={(event) => { event.stopPropagation(); toggle(key); }} onDoubleClick={(event) => event.stopPropagation()}><Chevron /></button>
            <span className={`name ellipsis ${item.error ? "error-text" : ""}`}>{item.name ?? T("Default")}</span>
            {item.local && <span className="badge">{T("Local")}</span>}
            {key === activeProfileKey(profiles) && <span className="badge accent">{T("Active")}</span>}
          </div>;
        })}
      </div>
    </div>
  );
}
