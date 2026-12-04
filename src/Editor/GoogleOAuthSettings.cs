using System;
using System.Threading;
using System.Threading.Tasks;
using HolySheet.Core.Config;
using HolySheet.Core.Sources;
using UnityEngine;
using UnityEngine.UIElements;
using static HolySheet.Editor.HolySheetText;

namespace HolySheet.Editor
{
    public sealed class GoogleOAuthSettings : VisualElement
    {
        private readonly GoogleAuthConfig auth;
        private readonly string baseDirectory;
        private readonly Action changed;
        private readonly GoogleOAuth oauth;
        private readonly VisualElement settings = new VisualElement();
        private readonly VisualElement clientFields = new VisualElement();
        private readonly Label account = new Label();
        private readonly HelpBox notice = new HelpBox();
        private readonly Button signIn;
        private readonly Button signOut;
        private readonly Button cancel;
        private string draft;
        private bool busy;
        private CancellationTokenSource cancellation;

        public GoogleOAuthSettings(GoogleAuthConfig auth, string baseDirectory, Action changed, GoogleOAuth oauth = null, Func<string, VisualElement, VisualElement> wrapField = null)
        {
            this.auth = auth;
            this.baseDirectory = baseDirectory;
            this.changed = changed;
            this.oauth = oauth ?? GoogleOAuth.Default;
            AddToClassList("holysheet-oauth");
            Add(settings);
            settings.Add(wrapField == null ? clientFields : wrapField("oauthClient", clientFields));
            BuildClientFields();
            var write = new Toggle(T("Allow editing Google Sheets")) { value = auth.OAuthWriteAccess, name = "oauth-write" };
            write.AddToClassList(BaseField<bool>.alignedFieldUssClassName);
            write.tooltip = T("Sign in again after enabling this to grant permission to push changes.");
            write.RegisterValueChangedCallback(change =>
            {
                auth.OAuthWriteAccess = change.newValue;
                changed();
                RefreshAccount();
            });
            settings.Add(wrapField == null ? write : wrapField("oauthWriteAccess", write));
            Add(account);
            var buttons = new VisualElement();
            buttons.AddToClassList("holysheet-buttons");
            Add(buttons);
            signIn = new Button(() => _ = RunAccount(true)) { text = T("Sign in with Google"), name = "oauth-sign-in" };
            signOut = new Button(() => _ = RunAccount(false)) { text = T("Sign out"), name = "oauth-sign-out" };
            cancel = new Button(() => cancellation?.Cancel()) { text = T("Cancel") };
            buttons.Add(signIn);
            buttons.Add(signOut);
            buttons.Add(cancel);
            Add(notice);
            RegisterCallback<DetachFromPanelEvent>(_ => cancellation?.Cancel());
            RefreshAccount();
        }

        private void BuildClientFields()
        {
            clientFields.Clear();
            draft = auth.OAuthClient?.ToJson() ?? "";
            var json = CreateJsonField(false);
            clientFields.Add(json);
            var buttons = new VisualElement();
            buttons.AddToClassList("holysheet-buttons");
            var visibility = new Button { text = T("Show"), name = "oauth-show" };
            visibility.clicked += () =>
            {
                bool show = json.isPasswordField;
                clientFields.Remove(json);
                json = CreateJsonField(show);
                clientFields.Insert(0, json);
                visibility.text = T(show ? "Hide" : "Show");
            };
            buttons.Add(visibility);
            buttons.Add(new Button(() => Import(() => oauth.ImportClient(draft))) { text = T("Apply JSON"), name = "oauth-apply" });
            clientFields.Add(buttons);
        }

        private TextField CreateJsonField(bool show)
        {
            var json = new TextField(T("OAuth client JSON"))
            {
                name = "oauth-json", isPasswordField = !show, multiline = show, maskChar = '*', maxLength = 65536
            };
            json.SetValueWithoutNotify(show ? draft : draft.Replace("\r", "").Replace("\n", ""));
            json.AddToClassList(BaseField<string>.alignedFieldUssClassName);
            json.EnableInClassList("holysheet-oauth-json", show);
            json.tooltip = T("The Desktop OAuth JSON, including its client secret, is saved in this profile. User login tokens stay on this computer.");
            json.RegisterValueChangedCallback(change =>
            {
                draft = change.newValue;
                RefreshAccount();
            });
            return json;
        }

        private void Import(Func<GoogleOAuthClient> read)
        {
            try
            {
                GoogleOAuthClient client = read();
                auth.OAuthClient = client;
                auth.OAuthClientFile = null;
                changed();
                BuildClientFields();
                RefreshAccount();
            }
            catch (Exception exception)
            {
                RefreshAccount();
                ShowNotice(exception.Message, HelpBoxMessageType.Error);
            }
        }

        private async Task RunAccount(bool signingIn)
        {
            if (busy) return;
            busy = true;
            cancellation = new CancellationTokenSource();
            settings.SetEnabled(false);
            signIn.SetEnabled(false);
            signOut.SetEnabled(false);
            cancel.style.display = signingIn ? DisplayStyle.Flex : DisplayStyle.None;
            ShowNotice(signingIn ? T("Complete sign-in in your browser.") : "", HelpBoxMessageType.Info);
            string error = null;
            try
            {
                if (signingIn) await oauth.SignInAsync(auth, baseDirectory, Application.OpenURL, cancellation.Token);
                else await oauth.SignOutAsync(auth, baseDirectory, cancellation.Token);
            }
            catch (OperationCanceledException) { error = T("Google sign-in cancelled."); }
            catch (Exception exception) { error = exception.Message; }
            finally
            {
                cancellation.Dispose();
                cancellation = null;
                busy = false;
                settings.SetEnabled(true);
                RefreshAccount();
                if (error != null) ShowNotice(error, HelpBoxMessageType.Warning);
            }
        }

        private void RefreshAccount()
        {
            if (signIn == null) return;
            cancel.style.display = DisplayStyle.None;
            account.text = T("Not connected on this computer");
            signIn.SetEnabled(false);
            signOut.SetEnabled(false);
            ShowNotice("", HelpBoxMessageType.Info);
            if (auth.OAuthClient == null && string.IsNullOrWhiteSpace(auth.OAuthClientFile)) return;
            bool applied = draft == (auth.OAuthClient?.ToJson() ?? "");
            try
            {
                GoogleOAuthStatus status = oauth.Status(auth, baseDirectory);
                signIn.SetEnabled(applied);
                signOut.SetEnabled(status.SignedIn);
                if (status.SignedIn) account.text = F("Connected as {0}", status.Account);
                if (status.SignedIn && auth.OAuthWriteAccess && !status.CanWrite)
                    ShowNotice(T("Sign in again to allow editing Google Sheets."), HelpBoxMessageType.Warning);
            }
            catch (Exception exception)
            {
                signIn.SetEnabled(applied);
                ShowNotice(exception.Message, HelpBoxMessageType.Error);
            }
        }

        private void ShowNotice(string text, HelpBoxMessageType type)
        {
            notice.text = text;
            notice.messageType = type;
            notice.style.display = string.IsNullOrEmpty(text) ? DisplayStyle.None : DisplayStyle.Flex;
        }
    }
}
