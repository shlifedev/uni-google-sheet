// Mirrors GoogleOAuthSettings.cs: public project settings and per-computer Google sign-in.
import { useEffect, useRef, useState, type ReactNode } from "react";
import { OverrideField } from "./ProfileInheritance";
import { F, T } from "../i18n";
import { rpc } from "../rpc";
import type { AuthConfig, GoogleAccountStatus } from "../types";

function Row({ label, help, children }: { label: string; help?: string; children: ReactNode }) {
  return <div className="form-row" title={help}><label>{label}</label><div className="controls">{children}</div></div>;
}

export function GoogleOAuthSettings({ auth, onChange }: { auth: AuthConfig; onChange: (change: (auth: AuthConfig) => void) => void }) {
  const savedJson = auth.oauthClient ? JSON.stringify(auth.oauthClient, null, 2) : "";
  const [draft, setDraft] = useState(savedJson);
  const [showJson, setShowJson] = useState(false);
  const [status, setStatus] = useState<GoogleAccountStatus | null>(null);
  const [notice, setNotice] = useState("");
  const [operation, setOperation] = useState<"idle" | "import" | "signin" | "signout">("idle");
  const signingIn = useRef(false);
  const busy = operation !== "idle";
  const configured = Boolean(auth.oauthClient || auth.oauthClientFile);

  useEffect(() => { setDraft(savedJson); setShowJson(false); }, [savedJson, auth.oauthClientFile]);
  useEffect(() => () => {
    if (signingIn.current) void rpc.cancelGoogleSignIn().catch(() => {});
  }, []);

  useEffect(() => {
    let active = true;
    setStatus(null);
    setNotice("");
    if (configured) {
      void rpc.googleAccountStatus(auth).then(
        (value) => { if (active) setStatus(value); },
        (error: unknown) => { if (active) setNotice(String(error)); },
      );
    }
    return () => { active = false; };
  }, [auth]);

  async function importClient() {
    setOperation("import");
    setNotice("");
    try {
      const { client } = await rpc.importGoogleClient({ json: draft });
      setDraft(JSON.stringify(client, null, 2));
      setShowJson(false);
      onChange((next) => { next.oauthClient = client; delete next.oauthClientFile; });
    } catch (error) { setNotice(String(error)); }
    finally { setOperation("idle"); }
  }

  async function runAccount(signIn: boolean) {
    setOperation(signIn ? "signin" : "signout");
    signingIn.current = signIn;
    setNotice("");
    try { setStatus(await (signIn ? rpc.signInGoogle(auth) : rpc.signOutGoogle(auth))); }
    catch (error) {
      setNotice(String(error));
      try { setStatus(await rpc.googleAccountStatus(auth)); } catch { setStatus(null); }
    } finally {
      signingIn.current = false;
      setOperation("idle");
    }
  }

  return (
    <div className="google-oauth">
      <fieldset disabled={busy}>
        <OverrideField field="auth/oauthClient"><div className="oauth-client-edit">
        <Row label={T("OAuth client JSON")} help={T("The Desktop OAuth JSON, including its client secret, is saved in this profile. User login tokens stay on this computer.")}>
          {showJson ? (
            <textarea className="field mono oauth-json" aria-label={T("OAuth client JSON")} value={draft} maxLength={65536} spellCheck={false} onChange={(event) => setDraft(event.target.value)} />
          ) : (
            <input type="password" className="field mono" aria-label={T("OAuth client JSON")} value={draft} maxLength={65536} autoComplete="off" onChange={(event) => setDraft(event.target.value)} />
          )}
        </Row>
        <div className="button-row">
          <button className="button" aria-pressed={showJson} onClick={() => setShowJson(!showJson)}>{T(showJson ? "Hide" : "Show")}</button>
          <button className="button" onClick={() => void importClient()}>{T("Apply JSON")}</button>
        </div>
        </div></OverrideField>
        <Row label={T("Allow editing Google Sheets")} help={T("Sign in again after enabling this to grant permission to push changes.")}>
          <OverrideField field="auth/oauthWriteAccess"><input type="checkbox" aria-label={T("Allow editing Google Sheets")} checked={auth.oauthWriteAccess ?? false} onChange={(event) => onChange((next) => { next.oauthWriteAccess = event.target.checked; })} /></OverrideField>
        </Row>
      </fieldset>
      <div className="oauth-account">{status?.account ? F("Connected as {0}", status.account) : T("Not connected on this computer")}</div>
      <div className="button-row">
        <button className="button" disabled={busy || !configured || draft !== savedJson} onClick={() => void runAccount(true)}>{T("Sign in with Google")}</button>
        <button className="button" disabled={busy || !status?.signedIn} onClick={() => void runAccount(false)}>{T("Sign out")}</button>
        {operation === "signin" && <button className="button" onClick={() => void rpc.cancelGoogleSignIn().catch((error: unknown) => setNotice(String(error)))}>{T("Cancel")}</button>}
      </div>
      {operation === "signin" && <div className="notice">{T("Complete sign-in in your browser.")}</div>}
      {notice && <div className="notice warning selectable">{notice}</div>}
      {!notice && status?.signedIn && auth.oauthWriteAccess && !status.canWrite && <div className="notice warning">{T("Sign in again to allow editing Google Sheets.")}</div>}
    </div>
  );
}
