import type { ProfileItem, ProfilesState } from "../types";

export function shownProfile(profiles: ProfilesState, chosen: string | null | undefined): ProfileItem {
  const wanted = chosen === undefined ? profiles.active : chosen;
  return profiles.items.find((item) => item.name === wanted) ?? profiles.items.find((item) => item.name === profiles.active) ?? profiles.items[0];
}

export function canUseProfile(profiles: ProfilesState, name: string | null, running: boolean): boolean {
  return name !== profiles.active && !running && profiles.selectedBy !== "environment";
}
