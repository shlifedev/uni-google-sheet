using System.Collections;
using System.Collections.Generic;
using HolySheet.Core.Config;
using HolySheet.Core.Sources;
using HolySheet.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace HolySheet.Dev.Tests
{
    public class GoogleOAuthEditorTests
    {
        private sealed class TestWindow : EditorWindow { }
        private static void Click(Button button)
        {
            using var submit = NavigationSubmitEvent.GetPooled();
            submit.target = button;
            button.SendEvent(submit);
        }

        private sealed class Store : IGoogleOAuthStore
        {
            public readonly Dictionary<string, string> Values = new Dictionary<string, string>();
            public string Read(string key) => Values.TryGetValue(key, out string value) ? value : null;
            public void Write(string key, string value) => Values[key] = value;
            public void Delete(string key) => Values.Remove(key);
        }

        [UnityTest]
        public IEnumerator Pasted_JSON_is_saved_in_the_profile_and_available_when_reopened()
        {
            var store = new Store();
            var auth = new GoogleAuthConfig { Type = GoogleAuthType.OAuth };
            int saves = 0;
            var settings = new GoogleOAuthSettings(auth, ".", () => saves++, new GoogleOAuth(store));
            var window = ScriptableObject.CreateInstance<TestWindow>();
            window.rootVisualElement.Add(settings);
            window.Show();
            try
            {
                yield return null;
                settings.Q<TextField>("oauth-json").value = "{\"installed\":{\"client_id\":\"123.apps.googleusercontent.com\",\"project_id\":\"team\",\"client_secret\":\"SECRET\"}}";
                Assert.That(saves, Is.Zero);
                Assert.That(auth.OAuthClient, Is.Null);
                Click(settings.Q<Button>("oauth-apply"));
                Assert.That(saves, Is.EqualTo(1));
                Assert.That(auth.OAuthClient.ClientId, Is.EqualTo("123.apps.googleusercontent.com"));
                Assert.That(settings.Q<TextField>("oauth-json").value, Does.Contain("SECRET"));
                Assert.That(store.Values, Is.Empty);
                var reopened = new GoogleOAuthSettings(auth, ".", () => { }, new GoogleOAuth(new Store()));
                Assert.That(reopened.Q<TextField>("oauth-json").value, Does.Contain("SECRET"));
                Assert.That(settings.Q<TextField>("oauth-json").isPasswordField, Is.True);
                Assert.That(reopened.Q<TextField>("oauth-json").isPasswordField, Is.True);
                Assert.That(settings.Q<TextField>("oauth-client-id"), Is.Null);
                Assert.That(settings.Q<DropdownField>("oauth-mode"), Is.Null);
                Assert.That(settings.Q<TextField>("oauth-file"), Is.Null);
                Assert.That(settings.Q<Button>("oauth-sign-in").enabledSelf, Is.True);
                Assert.That(settings.Q<Button>("oauth-sign-out").enabledSelf, Is.False);
            }
            finally { window.Close(); }
        }

        [UnityTest]
        public IEnumerator A_service_account_key_is_rejected_without_saving_or_replacing_the_client()
        {
            var store = new Store();
            var auth = new GoogleAuthConfig { Type = GoogleAuthType.OAuth };
            int saves = 0;
            var settings = new GoogleOAuthSettings(auth, ".", () => saves++, new GoogleOAuth(store));
            var window = ScriptableObject.CreateInstance<TestWindow>();
            window.rootVisualElement.Add(settings);
            window.Show();
            try
            {
                yield return null;
                settings.Q<TextField>("oauth-json").value = "{\"type\":\"service_account\",\"private_key\":\"SECRET\"}";
                Click(settings.Q<Button>("oauth-apply"));
                Assert.That(saves, Is.Zero);
                Assert.That(auth.OAuthClient, Is.Null);
                Assert.That(store.Values, Is.Empty);
                Assert.That(settings.Q<HelpBox>().text, Does.Not.Contain("SECRET"));
                Assert.That(settings.Q<HelpBox>().messageType, Is.EqualTo(HelpBoxMessageType.Error));
            }
            finally { window.Close(); }
        }

        [UnityTest]
        public IEnumerator Showing_and_hiding_JSON_preserves_the_draft_and_unsaved_edits_block_sign_in()
        {
            var store = new Store();
            var auth = new GoogleAuthConfig
            {
                Type = GoogleAuthType.OAuth,
                OAuthClient = GoogleOAuthClient.Parse("{\"installed\":{\"client_id\":\"123.apps.googleusercontent.com\",\"client_secret\":\"SECRET\"}}")
            };
            int saves = 0;
            var settings = new GoogleOAuthSettings(auth, ".", () => saves++, new GoogleOAuth(store));
            var window = ScriptableObject.CreateInstance<TestWindow>();
            window.rootVisualElement.Add(settings);
            window.Show();
            try
            {
                yield return null;
                var json = settings.Q<TextField>("oauth-json");
                Assert.That(json.isPasswordField, Is.True);
                Assert.That(json.maskChar, Is.EqualTo('*'));
                Assert.That(settings.Q<Button>("oauth-sign-in").enabledSelf, Is.True);
                Click(settings.Q<Button>("oauth-show"));
                json = settings.Q<TextField>("oauth-json");
                Assert.That(json.isPasswordField, Is.False);
                Assert.That(json.multiline, Is.True);
                Assert.That(json.value, Is.EqualTo(auth.OAuthClient.ToJson()));
                string edited = json.value.Replace("SECRET", "NEW_SECRET");
                json.value = edited;
                Assert.That(settings.Q<Button>("oauth-sign-in").enabledSelf, Is.False);
                Click(settings.Q<Button>("oauth-show"));
                json = settings.Q<TextField>("oauth-json");
                Assert.That(json.isPasswordField, Is.True);
                Assert.That(saves, Is.Zero);
                Click(settings.Q<Button>("oauth-show"));
                json = settings.Q<TextField>("oauth-json");
                Assert.That(json.value, Is.EqualTo(edited));
                Click(settings.Q<Button>("oauth-apply"));
                Assert.That(saves, Is.EqualTo(1));
                Assert.That(auth.OAuthClient.ClientSecret, Is.EqualTo("NEW_SECRET"));
                Assert.That(settings.Q<TextField>("oauth-json").isPasswordField, Is.True);
                Assert.That(settings.Q<Button>("oauth-sign-in").enabledSelf, Is.True);
                Assert.That(store.Values, Is.Empty);
            }
            finally { window.Close(); }
        }
    }
}
