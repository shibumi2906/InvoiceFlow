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

function NavIcon({ kind }: { kind: "overview" | "invoices" | "approvals" | "suppliers" | "users" | "audit" }) {
  const props = { width: 16, height: 16, viewBox: "0 0 16 16", fill: "none", stroke: "currentColor", strokeWidth: 1.5, strokeLinecap: "round" as const, strokeLinejoin: "round" as const };
  switch (kind) {
    case "overview":
      return <svg {...props}><rect x="2" y="2" width="5" height="5" rx="1.1" /><rect x="9" y="2" width="5" height="5" rx="1.1" /><rect x="2" y="9" width="5" height="5" rx="1.1" /><rect x="9" y="9" width="5" height="5" rx="1.1" /></svg>;
    case "invoices":
      return <svg {...props}><path d="M4 2.2h5.5L13 5.7v8.1a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1V3.2a1 1 0 0 1 1-1Z" /><path d="M9.5 2.2v3.5H13" /><path d="M5.5 8.5h5M5.5 11.2h3.5" /></svg>;
    case "approvals":
      return <svg {...props}><circle cx="8" cy="8" r="6" /><path d="m5.5 8.1 1.7 1.7 3.4-3.6" /></svg>;
    case "suppliers":
      return <svg {...props}><path d="M2.5 13.5V4.5l4.5-2v11M7 6.5l6.5 2v5H2.5" /><path d="M4.8 6h.4M4.8 8.5h.4M10 9.5h1M10 11.5h1" /></svg>;
    case "users":
      return <svg {...props}><circle cx="6.2" cy="5.5" r="2.3" /><path d="M2.2 13.3c.5-2 2.1-3.1 4-3.1s3.5 1.1 4 3.1" /><path d="M11.3 4.8a2 2 0 0 1 0 3.4M12.2 10.4c1 .4 1.7 1.3 2 2.9" /></svg>;
    case "audit":
      return <svg {...props}><path d="M3 4.2h10M3 8h10M3 11.8h6.5" /><circle cx="12.5" cy="11.8" r="1.5" /></svg>;
  }
}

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
    <div className="login-layout">
      <section className="login-showcase" aria-label="Product overview">
        <Brand />
        <div className="showcase-copy">
          <h2>Review supplier invoices with the original in view.</h2>
          <p>Verify extracted details, catch duplicates before approval, and send verified invoices to a second reviewer.</p>
        </div>
      </section>
      <section className="login-panel" aria-labelledby="login-heading">
        <div className="login-mobile-brand"><Brand /></div>
        <div className="login-header">
          <h1 id="login-heading">Sign in</h1>
          <p className="muted">Access your organization workspace</p>
        </div>
        {sessionNotice && <p className="notice" role="status">{sessionNotice}</p>}
        <Alert error={error} />
        {loading ? <p role="status">Checking your session…</p> : <form className="login-form" onSubmit={logIn}>
          <label>Email<input name="email" type="email" autoComplete="username" placeholder="name@company.com" required /></label>
          <label>Password<input name="password" type="password" autoComplete="current-password" required /></label>
          <button type="submit" disabled={working}>{working ? "Signing in…" : "Sign in"}</button>
        </form>}
      </section>
    </div>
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

  function nav(label: string, href: string, icon: "overview" | "invoices" | "approvals" | "suppliers" | "users" | "audit") {
    return <a aria-current={activePage === label ? "page" : undefined} href={href}>
      <span className="nav-icon" aria-hidden="true"><NavIcon kind={icon} /></span>{label}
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
        {nav("Overview", "#/", "overview")}
        {nav("Invoices", "#/invoices", "invoices")}
        {approver && nav("Approvals", "#/approvals", "approvals")}
        {nav("Suppliers", "#/suppliers", "suppliers")}
        {admin && <div className="nav-section"><p>Administration</p>
          {nav("Users", "#/users", "users")}
          {nav("Audit log", "#/audit", "audit")}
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
