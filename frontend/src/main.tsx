import { StrictMode, useEffect, useState } from "react";
import type { FormEvent, ReactNode } from "react";
import { createRoot } from "react-dom/client";
import { getProfile, signIn, signOut } from "./auth";
import type { Profile } from "./auth";
import { Dashboard } from "./dashboard";
import { Audit, Suppliers, Users } from "./directory";
import { Invoices, Upload } from "./invoices";
import { Review } from "./review";
import { Alert } from "./ui";
import "./styles.css";

function Brand() {
  return <span className="brand"><span className="brand-mark" aria-hidden="true"><i /><i /><i /></span>InvoiceFlow</span>;
}

function App() {
  const [profile, setProfile] = useState<Profile | null>(null);
  const [loading, setLoading] = useState(true);
  const [working, setWorking] = useState(false);
  const [error, setError] = useState<unknown>(null);
  const [sessionNotice, setSessionNotice] = useState("");
  const [location, setLocation] = useState(() => window.location.hash.slice(1) || "/");

  useEffect(() => {
    let active = true;
    getProfile().then(
      (user) => { if (active) setProfile(user); },
      (reason) => { if (active) setError(reason); },
    ).finally(() => { if (active) setLoading(false); });

    function routeChanged() {
      setLocation(window.location.hash.slice(1) || "/");
      window.scrollTo(0, 0);
    }
    function sessionEnded() {
      setProfile(null);
      setSessionNotice("Your session has ended. Sign in again to continue.");
    }
    window.addEventListener("hashchange", routeChanged);
    window.addEventListener("invoiceflow:session-ended", sessionEnded);
    return () => {
      active = false;
      window.removeEventListener("hashchange", routeChanged);
      window.removeEventListener("invoiceflow:session-ended", sessionEnded);
    };
  }, []);

  async function logIn(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const form = event.currentTarget;
    const values = new FormData(form);
    setWorking(true);
    setError(null);
    try {
      const user = await signIn(String(values.get("email")), String(values.get("password")));
      form.reset();
      setSessionNotice("");
      setProfile(user);
    } catch (reason) { setError(reason); }
    finally { setWorking(false); }
  }

  async function logOut() {
    setWorking(true);
    setError(null);
    try {
      await signOut();
      setProfile(null);
      window.location.hash = "/";
    } catch (reason) { setError(reason); }
    finally { setWorking(false); }
  }

  if (!profile || loading) return <main className="login-shell">
    <section className="login-panel" aria-labelledby="login-heading">
      <Brand />
      <h1 id="login-heading">Sign in</h1>
      {sessionNotice && <p className="notice" role="status">{sessionNotice}</p>}
      <Alert error={error} />
      {loading ? <p role="status">Checking your session…</p> : <form className="login-form" onSubmit={logIn}>
        <label>Email<input name="email" type="email" autoComplete="username" required /></label>
        <label>Password<input name="password" type="password" autoComplete="current-password" required /></label>
        <button type="submit" disabled={working}>{working ? "Signing in…" : "Sign in"}</button>
      </form>}
    </section>
  </main>;

  return <Workspace profile={profile} route={location} onLogOut={logOut} working={working} error={error} />;
}

function Workspace({ profile, route, onLogOut, working, error }: {
  profile: Profile; route: string; onLogOut: () => void; working: boolean; error: unknown;
}) {
  const [path, search] = route.split("?", 2);
  const params = new URLSearchParams(search);
  const operator = profile.roles.includes("Operator");
  const approver = profile.roles.includes("Approver");
  const admin = profile.roles.includes("Administrator");
  const id = /^\/invoices\/([0-9a-f-]{36})$/i.exec(path)?.[1];
  let page: ReactNode;
  let activePage: string;
  switch (path) {
    case "/":
      activePage = "Overview";
      page = <Dashboard canUpload={operator} />;
      break;
    case "/invoices":
      activePage = "Invoices";
      page = <Invoices key={route} canUpload={operator} canExport={operator || approver} initialStatus={params.get("status")} />;
      break;
    case "/upload":
      activePage = "Invoices";
      page = operator ? <Upload /> : <Unavailable />;
      break;
    case "/approvals":
      activePage = "Approvals";
      page = approver ? <Invoices key="approvals" approval canUpload={false} canExport={false} /> : <Unavailable />;
      break;
    case "/suppliers":
      activePage = "Suppliers";
      page = <Suppliers canEdit={operator} />;
      break;
    case "/users":
      activePage = "Users";
      page = admin ? <Users /> : <Unavailable />;
      break;
    case "/audit":
      activePage = "Audit log";
      page = admin ? <Audit /> : <Unavailable />;
      break;
    default:
      activePage = id ? "Invoices" : "Overview";
      page = id ? <Review key={id} id={id} profile={profile} /> : <Unavailable />;
  }

  function nav(label: string, href: string, icon: string) {
    return <a aria-current={activePage === label ? "page" : undefined} href={href}>
      <span className="nav-icon" aria-hidden="true">{icon}</span>{label}
    </a>;
  }

  return <div className="workspace">
    <a className="skip" href="#main-content" onClick={(event) => {
      event.preventDefault();
      document.getElementById("main-content")?.focus();
    }}>Skip to content</a>
    <aside className="sidebar">
      <a className="sidebar-brand" href="#/" aria-label="InvoiceFlow home"><Brand /></a>
      <nav aria-label="Main navigation">
        {nav("Overview", "#/", "▦")}
        {nav("Invoices", "#/invoices", "▤")}
        {approver && nav("Approvals", "#/approvals", "✓")}
        {nav("Suppliers", "#/suppliers", "◇")}
        {admin && <div className="nav-section"><p>Administration</p>
          {nav("Users", "#/users", "○")}
          {nav("Audit log", "#/audit", "≡")}
        </div>}
      </nav>
    </aside>
    <div className="workspace-body">
      <header className="topbar">
        <div className="breadcrumbs"><a href="#/">Workspace</a><span aria-hidden="true">/</span><span>{activePage}</span></div>
        <div className="account"><div className="avatar" aria-hidden="true">{profile.email[0]?.toUpperCase()}</div>
          <div className="account-copy"><strong>{profile.email}</strong><span>{profile.roles.join(" · ")}</span></div>
          <button className="secondary small" type="button" disabled={working} onClick={onLogOut}>
            {working ? "Signing out…" : "Sign out"}
          </button>
        </div>
      </header>
      <main id="main-content" tabIndex={-1} className="content">
        <Alert error={error} />
        {page}
      </main>
    </div>
  </div>;
}

function Unavailable() {
  return <section className="surface card"><h1>Page unavailable</h1><a href="#/">Return to overview</a></section>;
}

createRoot(document.getElementById("root")!).render(<StrictMode><App /></StrictMode>);
