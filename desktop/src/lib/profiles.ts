import type { ProfileItem, ProfileReference, ProfilesState } from "../types";

export function profileKey(item: ProfileItem): string {
  return item.key ?? (item.name === null ? "default" : `${item.local ? "local" : "shared"}:${item.name}`);
}

export function referenceKey(reference: ProfileReference): string {
  return reference.scope === "default" ? "default" : `${reference.scope}:${reference.name}`;
}

export function profileReference(item: ProfileItem): ProfileReference {
  return item.name === null ? { scope: "default" } : { scope: item.local ? "local" : "shared", name: item.name };
}

export function activeProfileKey(profiles: ProfilesState): string {
  if (profiles.activeKey) return profiles.activeKey;
  const item = profiles.items.find((entry) => entry.name === profiles.active && entry.local)
    ?? profiles.items.find((entry) => entry.name === profiles.active);
  return item ? profileKey(item) : "default";
}

export function shownProfile(profiles: ProfilesState, chosen: string | null | undefined): ProfileItem {
  const wanted = chosen === undefined ? activeProfileKey(profiles) : chosen;
  return profiles.items.find((item) => profileKey(item) === wanted)
    ?? profiles.items.find((item) => item.name === wanted && item.local)
    ?? profiles.items.find((item) => item.name === wanted)
    ?? profiles.items.find((item) => profileKey(item) === activeProfileKey(profiles))
    ?? profiles.items[0];
}

export function canUseProfile(profiles: ProfilesState, name: string | null, running: boolean): boolean {
  const item = shownProfile(profiles, name);
  return !item.shadowed && !item.error && profileKey(item) !== activeProfileKey(profiles) && !running && profiles.selectedBy !== "environment";
}

export function isDescendant(profiles: ProfilesState, candidate: ProfileItem, ancestor: ProfileItem): boolean {
  const visited = new Set<string>();
  let current: ProfileItem | undefined = candidate;
  while (current) {
    const key = profileKey(current);
    if (key === profileKey(ancestor)) return true;
    if (visited.has(key)) return false;
    visited.add(key);
    const parent: ProfileReference | null | undefined = current.parent;
    current = parent ? profiles.items.find((item) => profileKey(item) === referenceKey(parent)) : undefined;
  }
  return false;
}

export interface ProfileTreeRow {
  item: ProfileItem;
  depth: number;
  hasChildren: boolean;
}

export function profileTree(profiles: ProfilesState, collapsed: ReadonlySet<string>): ProfileTreeRow[] {
  const rows: ProfileTreeRow[] = [];
  const visited = new Set<string>();
  const children = new Map<string, ProfileItem[]>();
  for (const item of profiles.items) {
    if (item.name === null) continue;
    const key = item.parent ? referenceKey(item.parent) : "default";
    const siblings = children.get(key) ?? [];
    siblings.push(item);
    children.set(key, siblings);
  }
  for (const siblings of children.values()) siblings.sort((a, b) => (a.name ?? "").localeCompare(b.name ?? "") || profileKey(a).localeCompare(profileKey(b)));
  const visit = (item: ProfileItem, depth: number, visible: boolean) => {
    const key = profileKey(item);
    if (visited.has(key)) return;
    visited.add(key);
    const nested = children.get(key) ?? [];
    if (visible) rows.push({ item, depth, hasChildren: nested.length > 0 });
    for (const child of nested) visit(child, depth + 1, visible && !collapsed.has(key));
  };
  const root = profiles.items.find((item) => item.name === null);
  if (root) visit(root, 0, true);
  for (const item of profiles.items) if (!visited.has(profileKey(item))) visit(item, 0, true);
  return rows;
}
