import { describe, expect, it } from "vitest";
import { canUseProfile, shownProfile } from "../lib/profiles";
import type { ProfileItem, ProfilesState } from "../types";

function item(name: string | null): ProfileItem {
  return { name, local: false, error: null, config: null, sources: [], keyFileExists: false, keyIgnored: false };
}

function state(active: string | null, names: string[]): ProfilesState {
  return { active, selectedBy: "none", error: null, items: [item(null), ...names.map(item)] };
}

describe("shownProfile", () => {
  it("opens on the active profile until one is chosen", () => {
    expect(shownProfile(state("Dev", ["Dev", "Mine"]), undefined).name).toBe("Dev");
    expect(shownProfile(state(null, ["Dev"]), undefined).name).toBeNull();
  });

  it("shows the chosen profile, Default included", () => {
    expect(shownProfile(state("Dev", ["Dev", "Mine"]), "Mine").name).toBe("Mine");
    expect(shownProfile(state("Dev", ["Dev", "Mine"]), null).name).toBeNull();
  });

  it("falls back to the active profile when the chosen one is gone", () => {
    expect(shownProfile(state("Dev", ["Dev"]), "Removed").name).toBe("Dev");
    expect(shownProfile(state(null, ["Dev"]), "Removed").name).toBeNull();
  });

  it("falls back to Default when the active profile is missing too", () => {
    expect(shownProfile(state("Gone", ["Dev"]), undefined).name).toBeNull();
  });
});

describe("canUseProfile", () => {
  it("lets any profile but the active one be used", () => {
    expect(canUseProfile(state("Dev", ["Dev", "Mine"]), "Mine", false)).toBe(true);
    expect(canUseProfile(state("Dev", ["Dev", "Mine"]), null, false)).toBe(true);
    expect(canUseProfile(state("Dev", ["Dev", "Mine"]), "Dev", false)).toBe(false);
    expect(canUseProfile(state(null, ["Dev"]), null, false)).toBe(false);
  });

  it("refuses while a run is going or when HOLYSHEET_PROFILE picks the profile", () => {
    expect(canUseProfile(state("Dev", ["Dev", "Mine"]), "Mine", true)).toBe(false);
    expect(canUseProfile({ ...state("Dev", ["Dev", "Mine"]), selectedBy: "environment" }, "Mine", false)).toBe(false);
  });
});

describe("profile inheritance tree", () => {
  it("keeps children beneath their scoped parent and hides collapsed descendants", async () => {
    const { profileTree } = await import("../lib/profiles");
    const profiles = state(null, ["Dev", "Child"]);
    profiles.items[2].parent = { scope: "shared", name: "Dev" };
    profiles.items.push({ ...item("Dev"), local: true, parent: { scope: "default" } });
    expect(profileTree(profiles, new Set()).map(({ item, depth }) => [item.name, item.local, depth]))
      .toEqual([[null, false, 0], ["Dev", true, 1], ["Dev", false, 1], ["Child", false, 2]]);
    expect(profileTree(profiles, new Set(["shared:Dev"])).map(({ item }) => item.name)).toEqual([null, "Dev", "Dev"]);
    expect(shownProfile(profiles, "shared:Dev").local).toBe(false);
    expect(shownProfile(profiles, "local:Dev").local).toBe(true);
  });

  it("keeps cyclic and missing-parent entries visible for repair", async () => {
    const { profileTree, isDescendant } = await import("../lib/profiles");
    const profiles = state(null, ["A", "B", "Orphan"]);
    profiles.items[1].parent = { scope: "shared", name: "B" };
    profiles.items[2].parent = { scope: "shared", name: "A" };
    profiles.items[3].parent = { scope: "shared", name: "Missing" };
    const rows = profileTree(profiles, new Set());
    expect(rows).toHaveLength(4);
    expect(new Set(rows.map(({ item }) => item.name)).size).toBe(4);
    expect(isDescendant(profiles, profiles.items[1], profiles.items[2])).toBe(true);
    expect(isDescendant(profiles, profiles.items[1], profiles.items[3])).toBe(false);
  });
});
