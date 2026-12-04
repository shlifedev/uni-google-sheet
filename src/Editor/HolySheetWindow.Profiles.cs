#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using HolySheet.Core;
using HolySheet.Core.Config;
using UnityEditor;
using UnityEngine.UIElements;
using static HolySheet.Editor.HolySheetText;

namespace HolySheet.Editor
{
    public sealed partial class HolySheetWindow
    {
        private readonly Dictionary<string, int> _profileTreeIds = new();
        private readonly HashSet<string> _collapsedProfiles = new();
        private int _nextProfileTreeId;

        private ProfileReference SelectedReference => ProfileInheritance.ReferenceOf(_config!, _local, _selectedProfile);
        private ProfileConfig? SelectedDefinition => _selectedProfile == null ? null : ProfileInheritance.Get(_config!, _local, SelectedReference);
        private bool InheritedProfile => SelectedDefinition?.Sections[ProfileInheritance.ParentKey] != null;
        private bool SourceStructureEditable => !InheritedProfile || SelectedDefinition!.Sections["sources"] != null;

        private static ProfileEntry? ProfileEntryFor(ProfileListing listing, string? key) =>
            listing.Entries.FirstOrDefault(entry => entry.Reference.Key == key)
            ?? listing.Entries.FirstOrDefault(entry => entry.Name == key && entry.IsLocal)
            ?? listing.Entries.FirstOrDefault(entry => entry.Name == key);

        private static bool ProfileIsActive(ProfileListing listing, string? key)
        {
            if (key == null || key == "default") return listing.Active == null;
            ProfileEntry? entry = ProfileEntryFor(listing, key);
            return entry != null && entry.Name == listing.Active && (entry.IsLocal || !listing.Entries.Any(other => other.Name == entry.Name && other.IsLocal));
        }

        private VisualElement BuildInheritanceTree(ProfileListing listing)
        {
            var pane = new VisualElement();
            pane.AddToClassList("holysheet-profiles");
            var head = new VisualElement();
            head.AddToClassList("holysheet-profiles__head");
            var title = new Label(T("Profiles"));
            title.AddToClassList("holysheet-profiles__title");
            head.Add(title);
            Button? add = null;
            add = IconButton("Toolbar Plus", T("Add profile"), () =>
            {
                var menu = new GenericMenu();
                menu.AddItem(new UnityEngine.GUIContent(T("Copy · Shared")), false, () => AddProfile(false));
                menu.AddItem(new UnityEngine.GUIContent(T("Copy · Local")), false, () => AddProfile(true));
                if (!SelectedReference.IsLocal) menu.AddItem(new UnityEngine.GUIContent(T("Inherit · Shared")), false, () => AddInheritedProfile(false));
                menu.AddItem(new UnityEngine.GUIContent(T("Inherit · Local")), false, () => AddInheritedProfile(true));
                menu.DropDown(add!.worldBound);
            });
            add.AddToClassList("holysheet-profiles__add");
            head.Add(add);
            pane.Add(head);

            var children = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (ProfileEntry entry in listing.Entries)
            {
                string parent = "default";
                try { parent = ProfileInheritance.Parent(entry.Profile)?.Key ?? "default"; }
                catch (JsonFormatException) { parent = "invalid"; }
                if (!children.TryGetValue(parent, out List<string>? siblings)) children[parent] = siblings = new List<string>();
                siblings.Add(entry.Reference.Key);
            }
            int Id(string key)
            {
                if (!_profileTreeIds.TryGetValue(key, out int id)) _profileTreeIds[key] = id = ++_nextProfileTreeId;
                return id;
            }
            var visited = new HashSet<string>();
            TreeViewItemData<string> Node(string key)
            {
                visited.Add(key);
                var nested = new List<TreeViewItemData<string>>();
                if (children.TryGetValue(key, out List<string>? siblings))
                    foreach (string child in siblings.OrderBy(item => ProfileEntryFor(listing, item)?.Name, StringComparer.Ordinal))
                        if (!visited.Contains(child)) nested.Add(Node(child));
                return new TreeViewItemData<string>(Id(key), key, nested);
            }
            var roots = new List<TreeViewItemData<string>> { Node("default") };
            foreach (ProfileEntry entry in listing.Entries)
                if (!visited.Contains(entry.Reference.Key)) roots.Add(Node(entry.Reference.Key));
            var tree = new TreeView { fixedItemHeight = 22, selectionType = SelectionType.Single, reorderable = false };
            tree.AddToClassList("holysheet-fill");
            tree.SetRootItems(roots);
            tree.makeItem = MakeProfileRow;
            tree.bindItem = (element, index) => BindProfileRow(element, tree.GetItemDataForIndex<string>(index), listing);
            tree.Rebuild();
            tree.ExpandAll();
            foreach (string key in _collapsedProfiles)
                if (_profileTreeIds.TryGetValue(key, out int id)) tree.CollapseItem(id);
            string selected = _selectedProfile == null ? "default" : SelectedReference.Key;
            // Selecting a child should reveal it even if a previously collapsed ancestor hides it.
            tree.SetSelectionById(Id(selected));
            tree.itemExpandedChanged += change =>
            {
                string? key = _profileTreeIds.FirstOrDefault(pair => pair.Value == change.id).Key;
                if (key == null) return;
                if (change.isExpanded) _collapsedProfiles.Remove(key); else _collapsedProfiles.Add(key);
            };
            tree.selectionChanged += selectedItems =>
            {
                string? key = selectedItems.OfType<string>().FirstOrDefault();
                if (key != null) ChooseProfile(key == "default" ? null : key);
            };
            tree.itemsChosen += selectedItems =>
            {
                string? key = selectedItems.OfType<string>().FirstOrDefault();
                if (key != null && CanUseProfile(listing, key == "default" ? null : key)) UseProfile(key == "default" ? null : key);
            };
            pane.Add(tree);
            return pane;
        }

        private VisualElement BuildParentSelector(ProfileListing listing)
        {
            var row = new VisualElement();
            row.AddToClassList("holysheet-parent");
            if (_selectedProfile == null) return row;
            ProfileReference selected = SelectedReference;
            ProfileReference? parent = null;
            try { parent = ProfileInheritance.Parent(SelectedDefinition!); } catch (JsonFormatException) { }
            var references = new List<ProfileReference?> { null, ProfileReference.Default };
            references.AddRange(listing.Entries.Where(entry => entry.Error == null && (selected.IsLocal || !entry.IsLocal)
                && entry.Reference != selected && !HasAncestor(entry.Reference, selected)).Select(entry => (ProfileReference?)entry.Reference));
            if (parent != null && !references.Contains(parent)) references.Add(parent);
            var labels = references.Select(reference => reference == null ? T("Independent (legacy)")
                : reference == ProfileReference.Default ? T("Default") : reference.Name + " (" + T(reference.IsLocal ? "Local" : "Shared") + ")").ToList();
            var field = new DropdownField(T("Inherit from"), labels, parent == null ? 0 : references.IndexOf(parent));
            field.RegisterValueChangedCallback(change => EditInheritance(errors => ProfileInheritance.SetParent(_config!, _local, selected, references[labels.IndexOf(change.newValue)], errors)));
            row.Add(field);
            if (InheritedProfile) row.Add(new Label(T("Unchecked fields follow the parent. Detaching keeps the current settings.")));
            return row;
        }

        private bool HasAncestor(ProfileReference candidate, ProfileReference ancestor)
        {
            var visited = new HashSet<ProfileReference>();
            while (candidate != ProfileReference.Default && visited.Add(candidate))
            {
                if (candidate == ancestor) return true;
                try { candidate = ProfileInheritance.Parent(ProfileInheritance.Get(_config!, _local, candidate)) ?? ProfileReference.Default; }
                catch (JsonFormatException) { return false; }
            }
            return false;
        }

        private void EditInheritance(Func<DiagnosticBag, bool> edit)
        {
            if (_config == null || !LocalWritable(inPage: true)) return;
            var errors = new DiagnosticBag();
            if (!edit(errors)) { ShowProfileError(DescribeError(errors)); return; }
            SaveStores();
            SelectProfile(_selectedProfile);
            ShowPage();
        }

        private void AddInheritedProfile(bool local)
        {
            if (_config == null || (local && !LocalWritable(inPage: true))) return;
            var errors = new DiagnosticBag();
            string name = ProfileSelection.FreeName(_config, _local);
            if (!ProfileInheritance.Create(_config, _local, name, local, SelectedReference, errors)) { ShowProfileError(DescribeError(errors)); return; }
            SaveStores();
            SelectProfile((local ? "local:" : "shared:") + name);
            _focusProfileName = true;
            Refresh();
        }

        private VisualElement ProfileField(string path, VisualElement input)
        {
            if (!InheritedProfile || _settings == null || (path.StartsWith("sources/", StringComparison.Ordinal) && SourceStructureEditable)) return input;
            bool enabled = ProfileInheritance.IsOverridden(SelectedDefinition!, _settings, path);
            var row = new VisualElement { name = "profile-field-" + path };
            row.AddToClassList("holysheet-override");
            var toggle = new Toggle(T("Override")) { value = enabled, tooltip = T("Enable to keep this value in this profile. Disable to follow the parent.") };
            toggle.AddToClassList("holysheet-override__toggle");
            toggle.RegisterValueChangedCallback(change => EditInheritance(errors => ProfileInheritance.SetOverride(_config!, _local, SelectedReference, path, change.newValue, errors)));
            row.Add(toggle);
            input.style.flexGrow = 1;
            input.SetEnabled(enabled);
            row.Add(input);
            return row;
        }
    }
}
