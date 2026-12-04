using System;
using System.Collections;
using System.IO;
using System.Reflection;
using HolySheet.Core;
using HolySheet.Core.Config;
using HolySheet.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace HolySheet.Dev.Tests
{
    public class ProfileInheritanceEditorTests
    {
        [UnityTest]
        public IEnumerator Inherited_fields_toggle_without_materializing_other_settings()
        {
            string directory = Path.Combine(Path.GetTempPath(), "holysheet-inheritance-ui-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var config = new HolySheetConfig { BaseDirectory = directory };
            config.Sources.Add(new SourceConfig { Id = "tables", Type = SourceType.Csv, Path = directory });
            config.Output.Data = "ParentData";
            var local = new LocalProfiles();
            var errors = new DiagnosticBag();
            Assert.IsTrue(ProfileInheritance.Create(config, local, "Dev", false, ProfileReference.Default, errors));
            Assert.IsTrue(ProfileInheritance.Create(config, local, "Mine", true, new ProfileReference("shared", "Dev"), errors));
            var window = ScriptableObject.CreateInstance<HolySheetWindow>();
            HolySheetText.Override = HolySheetLanguage.English;
            try
            {
                window.Show();
                yield return null;
                yield return null;
                Set(window, "_config", config);
                Set(window, "_configSaved", config.ToJson());
                Set(window, "_local", local);
                Set(window, "_localError", null);
                Set(window, "_settings", ProfileInheritance.Resolve(config, local, new ProfileReference("local", "Mine")));
                Set(window, "_selectedProfile", "local:Mine");
                window.SelectPage("Settings");
                yield return null;
                VisualElement root = window.rootVisualElement;
                Assert.AreEqual(3, root.Q<TreeView>().GetTreeCount());
                Assert.AreEqual("local:Mine", root.Q<TreeView>().GetItemDataForIndex<string>(root.Q<TreeView>().selectedIndex));
                VisualElement row = root.Q("profile-field-output/data");
                Assert.IsFalse(row.Q<TextField>().enabledInHierarchy);
                row.Q<Toggle>().value = true;
                yield return null;
                row = root.Q("profile-field-output/data");
                Assert.IsTrue(row.Q<TextField>().enabledInHierarchy);
                row.Q<TextField>().value = "MyData";
                yield return null;
                Assert.AreEqual("MyData", ProfileInheritance.Resolve(config, local, new ProfileReference("local", "Mine")).Output.Data);
                Assert.IsNull(local.Profiles["Mine"].Sections["codegen"]);
                row.Q<Toggle>().value = false;
                yield return null;
                Assert.AreEqual("ParentData", root.Q("profile-field-output/data").Q<TextField>().value);
                Assert.IsNull(local.Profiles["Mine"].Sections["output"]);
                Assert.AreEqual("ParentData", config.Output.Data);
            }
            finally
            {
                window.Close();
                HolySheetText.Override = null;
                Directory.Delete(directory, true);
            }
        }

        private static void Set(HolySheetWindow window, string field, object value) =>
            typeof(HolySheetWindow).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(window, value);
    }
}
