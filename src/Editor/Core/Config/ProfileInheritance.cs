#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace HolySheet.Core.Config
{
    public sealed record ProfileReference(string Scope, string? Name = null)
    {
        public static ProfileReference Default { get; } = new("default");
        public bool IsLocal => Scope == "local";
        public string Key => Scope == "default" ? "default" : Scope + ":" + Name;
        public JsonObject ToJson() => Name == null ? JsonValue.Object().Set("scope", Scope) : JsonValue.Object().Set("scope", Scope).Set("name", Name);

        public static ProfileReference Parse(JsonValue value)
        {
            JsonObject data = value.AsObject ?? throw new JsonFormatException("inherits must be an object with scope and name.");
            string? scope = data.GetString("scope");
            string? name = data.GetString("name");
            if (scope == "default" && name == null) return Default;
            if ((scope == "shared" || scope == "local") && name != null && ProfileSelection.IsValidName(name) && !ProfileSelection.IsReserved(name))
                return new ProfileReference(scope, name);
            throw new JsonFormatException("inherits must reference default, or a named shared/local profile.");
        }
    }

    public static class ProfileInheritance
    {
        public const string ParentKey = "inherits";
        public const string SourcesKey = "sourceOverrides";

        public static ProfileReference ReferenceOf(HolySheetConfig config, LocalProfiles local, string? name) =>
            name == null ? ProfileReference.Default : name.StartsWith("shared:", StringComparison.Ordinal) ? new ProfileReference("shared", name.Substring(7))
                : name.StartsWith("local:", StringComparison.Ordinal) ? new ProfileReference("local", name.Substring(6))
                : new ProfileReference(local.Profiles.ContainsKey(name) ? "local" : "shared", name);

        public static IEnumerable<ProfileReference> References(HolySheetConfig config, LocalProfiles local) =>
            config.Profiles.Keys.Select(name => new ProfileReference("shared", name))
                .Concat(local.Profiles.Keys.Select(name => new ProfileReference("local", name)));

        public static ProfileConfig Get(HolySheetConfig config, LocalProfiles local, ProfileReference reference)
        {
            if (reference.Scope != "shared" && reference.Scope != "local") throw new JsonFormatException("Default does not have a profile definition.");
            if (reference.Name == null || !(reference.IsLocal ? local.Profiles : config.Profiles).TryGetValue(reference.Name, out ProfileConfig? profile))
                throw new JsonFormatException($"The parent profile '{reference.Key}' does not exist.");
            return profile;
        }

        public static ProfileReference? Parent(ProfileConfig profile) =>
            profile.Sections[ParentKey] is { } value ? ProfileReference.Parse(value) : null;

        public static HolySheetConfig Resolve(HolySheetConfig config, LocalProfiles local, ProfileReference reference) =>
            Resolve(config, local, reference, new List<ProfileReference>());

        private static HolySheetConfig Resolve(HolySheetConfig config, LocalProfiles local, ProfileReference reference, List<ProfileReference> chain)
        {
            if (reference == ProfileReference.Default) return config;
            if (chain.Contains(reference)) throw new JsonFormatException("Profile inheritance cycle: " + string.Join(" → ", chain.Concat(new[] { reference }).Select(item => item.Key)));
            chain.Add(reference);
            try
            {
                ProfileConfig profile = Get(config, local, reference);
                ProfileReference? parent = Parent(profile);
                if (parent == null)
                {
                    if (profile.Sections[SourcesKey] != null) throw new JsonFormatException("sourceOverrides requires inherits.");
                    HolySheetConfig legacy = config.ForProfile(profile);
                    ValidateSourceIds(legacy.ToSections().GetArray("sources")!);
                    return legacy;
                }
                if (!reference.IsLocal && parent.IsLocal) throw new JsonFormatException("A shared profile cannot inherit a local profile.");
                JsonObject root = Resolve(config, local, parent, chain).ToSections(keepEmptySigning: true);
                foreach (string section in ProfileConfig.SectionNames)
                {
                    if (profile.Sections[section] is not { } value) continue;
                    if (value.Kind != JsonKind.Null && (section == "sources" ? value.AsArray == null : value.AsObject == null))
                        throw new JsonFormatException($"'{section}' must be {(section == "sources" ? "an array" : "an object")}.");
                    root.Set(section, Merge(root[section], value));
                }
                IReadOnlyList<JsonValue> sources = root.GetArray("sources") ?? Array.Empty<JsonValue>();
                ValidateSourceIds(sources);
                if (profile.Sections[SourcesKey] is { } sourceValue)
                {
                    if (profile.Sections["sources"] != null) throw new JsonFormatException("Use either sources or sourceOverrides, not both.");
                    JsonObject patches = sourceValue.AsObject ?? throw new JsonFormatException("sourceOverrides must be an object keyed by source id.");
                    foreach (KeyValuePair<string, JsonValue> patch in patches.Members)
                    {
                        JsonObject source = sources.Select(item => item.AsObject!).FirstOrDefault(item => item.GetString("id") == patch.Key)
                            ?? throw new JsonFormatException($"The inherited source '{patch.Key}' no longer exists. Reset its override or override the whole source list.");
                        JsonObject fields = patch.Value.AsObject ?? throw new JsonFormatException("Each source override must be an object.");
                        if (fields["id"] != null || fields["type"] != null) throw new JsonFormatException("Changing source id/type requires a whole source list override.");
                        foreach (KeyValuePair<string, JsonValue> field in fields.Members)
                            source.Set(field.Key, Merge(source[field.Key], field.Value, field.Key == "auth"));
                    }
                }
                return HolySheetConfig.Parse(root.ToValue().ToJson(false), config.BaseDirectory);
            }
            catch (JsonFormatException exception)
            {
                if (chain.Count == 1) throw new JsonFormatException($"Profile '{reference.Key}': {exception.Message}");
                throw;
            }
            finally { chain.RemoveAt(chain.Count - 1); }
        }

        private static void ValidateSourceIds(IReadOnlyList<JsonValue> sources)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonValue value in sources)
            {
                JsonValue? id = value.AsObject?["id"];
                if (id == null) continue;
                if (string.IsNullOrWhiteSpace(id.AsString) || !ids.Add(id.AsString!))
                    throw new JsonFormatException("Source ids must be nonempty, unique strings within a source list.");
            }
        }

        private static JsonValue Merge(JsonValue? inherited, JsonValue patch, bool auth = false)
        {
            if (patch.AsObject is not { } fields) return patch.Clone();
            bool differentAuth = auth && fields["type"] != null && fields.GetString("type") != inherited?.AsObject?.GetString("type");
            JsonObject result = differentAuth ? JsonValue.Object() : inherited?.AsObject?.Clone() ?? JsonValue.Object();
            foreach (KeyValuePair<string, JsonValue> field in fields.Members)
                result.Set(field.Key, Merge(result[field.Key], field.Value, field.Key == "auth"));
            return result.ToValue();
        }

        private static void Store(HolySheetConfig config, LocalProfiles local, ProfileReference reference, ProfileConfig profile) =>
            (reference.IsLocal ? local.Profiles : config.Profiles)[reference.Name!] = profile;

        public static bool Create(HolySheetConfig config, LocalProfiles local, string name, bool isLocal, ProfileReference parent, DiagnosticBag diagnostics)
        {
            try
            {
                if (!isLocal && parent.IsLocal) throw new JsonFormatException("A shared profile cannot inherit a local profile.");
                Resolve(config, local, parent);
                return ProfileEdits.Add(config, local, name, isLocal, new ProfileConfig(JsonValue.Object().Set(ParentKey, parent.ToJson())), diagnostics);
            }
            catch (JsonFormatException error) { return Fail(diagnostics, error); }
        }

        public static bool SetParent(HolySheetConfig config, LocalProfiles local, ProfileReference reference, ProfileReference? parent, DiagnosticBag diagnostics)
        {
            try
            {
                ProfileConfig old = Get(config, local, reference);
                ProfileConfig next;
                if (parent == null) next = ProfileConfig.FromSettings(Resolve(config, local, reference));
                else if (old.Sections[ParentKey] == null)
                {
                    JsonObject before = Resolve(config, local, reference).ToSections(true);
                    JsonObject inherited = Resolve(config, local, parent).ToSections(true);
                    next = new ProfileConfig(Difference(inherited, before).Set(ParentKey, parent.ToJson()));
                }
                else next = new ProfileConfig(old.Sections.Clone().Set(ParentKey, parent.ToJson()));
                return Commit(config, local, reference, next, diagnostics);
            }
            catch (JsonFormatException error) { return Fail(diagnostics, error); }
        }

        public static bool UpdateSettings(HolySheetConfig config, LocalProfiles local, ProfileReference reference, HolySheetConfig settings, DiagnosticBag diagnostics)
        {
            try
            {
                ProfileConfig profile = Get(config, local, reference);
                if (Parent(profile) == null) return Commit(config, local, reference, ProfileConfig.FromSettings(settings), diagnostics);
                JsonObject before = Resolve(config, local, reference).ToSections(true);
                JsonObject after = settings.ToSections(true);
                JsonObject next = profile.Sections.Clone();
                JsonObject delta = Difference(before, after);
                if (delta["sources"] != null && next["sources"] == null)
                {
                    var oldSources = before.GetArray("sources")!;
                    var newSources = after.GetArray("sources")!;
                    if (oldSources.Count != newSources.Count || oldSources.Where((item, index) => item.AsObject!.GetString("id") != newSources[index].AsObject!.GetString("id") || item.AsObject!.GetString("type") != newSources[index].AsObject!.GetString("type")).Any())
                        throw new JsonFormatException("Enable the whole source list override before adding, removing, reordering or changing source types.");
                    JsonObject patches = next.GetObject(SourcesKey) ?? JsonValue.Object();
                    for (int index = 0; index < oldSources.Count; index++)
                    {
                        JsonObject changes = Difference(oldSources[index].AsObject!, newSources[index].AsObject!);
                        if (changes.Members.Count == 0) continue;
                        string id = oldSources[index].AsObject!.GetString("id") ?? throw new JsonFormatException("Enable the source field override before editing it.");
                        patches.Set(id, Merge(patches[id], changes.ToValue()));
                    }
                    next.Set(SourcesKey, patches);
                    delta.Remove("sources");
                }
                foreach (KeyValuePair<string, JsonValue> field in delta.Members) next.Set(field.Key, Merge(next[field.Key], field.Value));
                return Commit(config, local, reference, new ProfileConfig(next), diagnostics);
            }
            catch (JsonFormatException error) { return Fail(diagnostics, error); }
        }

        private static JsonObject Difference(JsonObject before, JsonObject after)
        {
            JsonObject result = JsonValue.Object();
            foreach (string key in before.Members.Select(item => item.Key).Concat(after.Members.Select(item => item.Key)).Distinct())
            {
                JsonValue previous = before[key] ?? JsonValue.Null;
                JsonValue next = after[key] ?? JsonValue.Null;
                if (previous.ToJson(false) == next.ToJson(false)) continue;
                result.Set(key, previous.AsObject is { } left && next.AsObject is { } right ? Difference(left, right).ToValue() : next.Clone());
            }
            return result;
        }

        public static bool IsOverridden(ProfileConfig profile, HolySheetConfig settings, string path)
        {
            string[] parts = PathParts(path);
            if (parts[0] == "sources" && parts.Length > 1)
            {
                if (profile.Sections["sources"] != null) return true;
                int index = SourceIndex(parts, settings);
                string? id = settings.Sources[index].Id;
                return id != null && At(profile.Sections.GetObject(SourcesKey)?.GetObject(id), parts.Skip(2)) != null;
            }
            return At(profile.Sections, parts) != null;
        }

        public static bool SetOverride(HolySheetConfig config, LocalProfiles local, ProfileReference reference, string path, bool enabled, DiagnosticBag diagnostics)
        {
            Action? undoId = null;
            try
            {
                ProfileConfig original = Get(config, local, reference);
                if (Parent(original) == null) throw new JsonFormatException("Choose an inherited profile before setting overrides.");
                HolySheetConfig settings = Resolve(config, local, reference);
                string[] parts = PathParts(path);
                JsonObject next = original.Sections.Clone();
                JsonObject values = settings.ToSections(true);
                if (parts[0] == "sources" && parts.Length > 1)
                {
                    if (next["sources"] != null) throw new JsonFormatException("The whole source list is already overridden.");
                    int index = SourceIndex(parts, settings);
                    if (parts.Length < 3 || parts[2] == "id" || parts[2] == "type") throw new JsonFormatException("Select a source field, or override the whole source list.");
                    string? id = settings.Sources[index].Id;
                    if (id == null && !enabled) return true;
                    if (id == null)
                    {
                        id = EnsureSourceId(config, local, Parent(original)!, index, out undoId);
                        settings.Sources[index].Id = id;
                    }
                    JsonObject patches = next.GetObject(SourcesKey) ?? JsonValue.Object();
                    JsonObject fields = patches.GetObject(id) ?? JsonValue.Object();
                    SetAt(fields, parts.Skip(2).ToArray(), enabled ? At(values.GetArray("sources")![index].AsObject, parts.Skip(2)) ?? JsonValue.Null : null);
                    if (fields.Members.Count == 0) patches.Remove(id); else patches.Set(id, fields);
                    if (patches.Members.Count == 0) next.Remove(SourcesKey); else next.Set(SourcesKey, patches);
                }
                else
                {
                    SetAt(next, parts, enabled ? At(values, parts) ?? JsonValue.Null : null);
                    if (parts[0] == "sources") next.Remove(SourcesKey);
                }
                bool saved = Commit(config, local, reference, new ProfileConfig(next), diagnostics);
                if (!saved) undoId?.Invoke();
                return saved;
            }
            catch (JsonFormatException error) { undoId?.Invoke(); return Fail(diagnostics, error); }
        }

        private static string[] PathParts(string path)
        {
            string[] parts = path.Split('/');
            if (parts.Any(string.IsNullOrEmpty) || !ProfileConfig.SectionNames.Contains(parts[0])) throw new JsonFormatException("Invalid profile field path.");
            return parts;
        }

        private static int SourceIndex(string[] parts, HolySheetConfig settings)
        {
            if (parts.Length < 2 || !int.TryParse(parts[1], out int index) || index < 0 || index >= settings.Sources.Count)
                throw new JsonFormatException("The source index is out of range.");
            return index;
        }

        private static JsonValue? At(JsonObject? root, IEnumerable<string> parts)
        {
            JsonValue? value = root?.ToValue();
            foreach (string part in parts) value = value?.AsObject?[part];
            return value;
        }

        private static void SetAt(JsonObject root, string[] parts, JsonValue? value)
        {
            if (parts.Length == 1)
            {
                if (value == null) root.Remove(parts[0]); else root.Set(parts[0], value.Clone());
                return;
            }
            JsonObject child = root.GetObject(parts[0]) ?? JsonValue.Object();
            SetAt(child, parts.Skip(1).ToArray(), value);
            if (child.Members.Count == 0) root.Remove(parts[0]); else root.Set(parts[0], child);
        }

        private static string EnsureSourceId(HolySheetConfig config, LocalProfiles local, ProfileReference owner, int index, out Action undo)
        {
            if (owner == ProfileReference.Default)
            {
                SourceConfig source = config.Sources[index];
                string? previous = source.Id;
                undo = () => source.Id = previous;
                return source.Id ??= Guid.NewGuid().ToString("N");
            }
            ProfileConfig profile = Get(config, local, owner);
            if (profile.Sections.GetArray("sources") is { } sources)
            {
                JsonObject source = sources[index].AsObject!;
                JsonValue? previous = source["id"];
                undo = () => { if (previous == null) source.Remove("id"); else source.Set("id", previous); };
                string id = source.GetString("id") ?? Guid.NewGuid().ToString("N");
                source.Set("id", id);
                return id;
            }
            return EnsureSourceId(config, local, Parent(profile) ?? ProfileReference.Default, index, out undo);
        }

        public static IReadOnlyList<string> OverridePaths(ProfileConfig profile, HolySheetConfig settings)
        {
            var paths = new List<string>();
            foreach (string section in ProfileConfig.SectionNames)
                if (profile.Sections[section] is { } value) AddPaths(paths, section, value);
            if (profile.Sections.GetObject(SourcesKey) is { } sources)
                for (int index = 0; index < settings.Sources.Count; index++)
                    if (settings.Sources[index].Id is { } id && sources[id] is { } value) AddPaths(paths, "sources/" + index, value);
            return paths;
        }

        private static void AddPaths(List<string> paths, string prefix, JsonValue value)
        {
            paths.Add(prefix);
            if (value.AsObject is { } fields)
                foreach (KeyValuePair<string, JsonValue> field in fields.Members) AddPaths(paths, prefix + "/" + field.Key, field.Value);
        }

        public static IEnumerable<ProfileReference> Children(HolySheetConfig config, LocalProfiles local, ProfileReference parent) =>
            References(config, local).Where(reference => RefersTo(Get(config, local, reference), parent));

        private static bool RefersTo(ProfileConfig profile, ProfileReference parent)
        {
            try { return Parent(profile) == parent; }
            catch (JsonFormatException) { return false; }
        }

        public static void RenameReferences(HolySheetConfig config, LocalProfiles local, ProfileReference before, ProfileReference after)
        {
            foreach (ProfileReference child in Children(config, local, before).ToList())
                Get(config, local, child).Sections.Set(ParentKey, after.ToJson());
        }

        private static bool Commit(HolySheetConfig config, LocalProfiles local, ProfileReference reference, ProfileConfig next, DiagnosticBag diagnostics)
        {
            ProfileConfig previous = Get(config, local, reference);
            Store(config, local, reference, next);
            try
            {
                var visited = new HashSet<ProfileReference>();
                var pending = new Stack<ProfileReference>();
                pending.Push(reference);
                while (pending.Count > 0)
                {
                    ProfileReference current = pending.Pop();
                    if (!visited.Add(current)) continue;
                    Resolve(config, local, current);
                    foreach (ProfileReference child in Children(config, local, current)) pending.Push(child);
                }
                return true;
            }
            catch (JsonFormatException error)
            {
                Store(config, local, reference, previous);
                return Fail(diagnostics, error);
            }
        }

        private static bool Fail(DiagnosticBag diagnostics, JsonFormatException error)
        {
            diagnostics.AddError("config", error.Message, "Check the profile parent and overrides.");
            return false;
        }
    }
}
