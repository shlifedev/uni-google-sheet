import { describe, expect, it } from "vitest";
import { shownProfile } from "../lib/profiles";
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
