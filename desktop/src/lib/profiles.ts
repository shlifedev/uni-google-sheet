import type { ProfileItem, ProfilesState } from "../types";

export function shownProfile(profiles: ProfilesState, chosen: string | null | undefined): ProfileItem {
  const wanted = chosen === undefined ? profiles.active : chosen;
  return profiles.items.find((item) => item.name === wanted) ?? profiles.items.find((item) => item.name === profiles.active) ?? profiles.items[0];
}
