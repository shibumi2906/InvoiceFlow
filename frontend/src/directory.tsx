import { useState } from "react";
import type { FormEvent } from "react";
import { query, writeJson } from "./api";
import { roles } from "./types";
import type { AuditEvent, DirectoryUser, Page, Role, Supplier } from "./types";
import { addDays, Alert, brief, displayTimestamp, Heading, Pagination, useResource } from "./ui";

type SupplierValues = Pick<Supplier, "name" | "country" | "taxId" | "email" | "phone">;
const supplierFields = [
  ["name", "Supplier name"], ["country", "Country code"], ["taxId", "Tax ID"], ["email", "Email"], ["phone", "Phone"],
] as const;

export function Suppliers({ canEdit }: { canEdit: boolean }) {
  const [page, setPage] = useState(1);
  const [search, setSearch] = useState("");
  const [edit, setEdit] = useState<Supplier | "new" | null>(null);
  const data = useResource<Page<Supplier>>(query("/api/suppliers", { q: search, page }));
  return <>
    <Heading title="Suppliers">{canEdit && <button onClick={() => setEdit("new")}>＋ Add supplier</button>}</Heading>
    <section className="surface filter-bar">
      <label>Search suppliers<input type="search" value={search} placeholder="Name or tax ID"
        onChange={(event) => { setPage(1); setSearch(event.target.value); }} /></label>
    </section>
    <Alert error={data.error} retry={data.reload} />
    {edit && <SupplierForm key={edit === "new" ? edit : edit.id + edit.version} supplier={edit === "new" ? null : edit}
      onClose={() => setEdit(null)} onSaved={() => { setEdit(null); data.reload(); }}
      onReload={() => { setEdit(null); data.reload(); }} />}
    <section className="surface table-panel">
      {!data.value && !data.error ? <p className="empty" role="status">Loading suppliers…</p> : null}
      {data.value && data.value.items.length === 0 && <p className="empty">No suppliers match your search.</p>}
      {data.value && data.value.items.length > 0 && <div className="table-scroll"><table>
        <thead><tr><th scope="col">Name</th><th scope="col">Country</th><th scope="col">Tax ID</th>
          <th scope="col">Email</th><th scope="col">Phone</th>{canEdit && <th scope="col"><span className="sr-only">Actions</span></th>}</tr></thead>
        <tbody>{data.value.items.map((supplier) => <tr key={supplier.id}>
          <td><strong>{supplier.name}</strong></td><td>{supplier.country ?? "—"}</td><td>{supplier.taxId ?? "—"}</td>
          <td>{supplier.email ?? "—"}</td><td>{supplier.phone ?? "—"}</td>
          {canEdit && <td><button className="secondary small" onClick={() => setEdit(supplier)}
            aria-label={`Edit supplier ${supplier.name}`}>Edit</button></td>}
        </tr>)}</tbody>
      </table></div>}
      {data.value && <Pagination page={data.value} onPage={setPage} />}
    </section>
  </>;
}

function SupplierForm({ supplier, onClose, onSaved, onReload }: {
  supplier: Supplier | null; onClose: () => void; onSaved: () => void; onReload: () => void;
}) {
  const [values, setValues] = useState<SupplierValues>(() => ({
    name: supplier?.name ?? "", country: supplier?.country ?? null, taxId: supplier?.taxId ?? null,
    email: supplier?.email ?? null, phone: supplier?.phone ?? null,
  }));
  const [working, setWorking] = useState(false);
  const [error, setError] = useState<unknown>(null);
  const changed = supplierFields.filter(([key]) => !supplier || values[key] !== supplier[key]);

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setWorking(true);
    setError(null);
    try {
      const payload = Object.fromEntries(changed.map(([key]) => [key, values[key]]));
      if (supplier) payload.version = supplier.version;
      await writeJson("/api/suppliers" + (supplier ? "/" + supplier.id : ""), supplier ? "PATCH" : "POST", payload);
      onSaved();
    } catch (reason) { setError(reason); }
    finally { setWorking(false); }
  }

  return <section className="surface card">
    <h2>{supplier ? "Edit supplier" : "New supplier"}</h2>
    <Alert error={error} retry={error instanceof Error && "status" in error && error.status === 409 ? onReload : undefined} />
    <form onSubmit={save}>
      <div className="form-grid three">{supplierFields.map(([key, label]) =>
        <label key={key}>{label}<input type={key === "email" ? "email" : key === "phone" ? "tel" : "text"}
          required={key === "name"} maxLength={key === "country" ? 2 : key === "email" ? 256 : key === "name" ? 200 : 100}
          placeholder={key === "country" ? "US" : undefined} value={values[key] ?? ""}
          onChange={(event) => setValues((previous) => ({ ...previous, [key]: event.target.value || (key === "name" ? "" : null) }))} /></label>)}</div>
      <div className="actions form-footer">
        <button type="submit" disabled={working || changed.length === 0}>Save supplier</button>
        <button type="button" className="secondary" onClick={onClose}>Cancel</button>
      </div>
    </form>
  </section>;
}

export function Users() {
  const [page, setPage] = useState(1);
  const [search, setSearch] = useState("");
  const [active, setActive] = useState("");
  const [edit, setEdit] = useState<DirectoryUser | "new" | null>(null);
  const data = useResource<Page<DirectoryUser>>(query("/api/admin/users", { q: search, isActive: active, page }));
  return <>
    <Heading title="Users"><button onClick={() => setEdit("new")}>＋ Add user</button></Heading>
    <section className="surface filter-bar">
      <label>Email<input type="search" value={search} placeholder="Search by email"
        onChange={(event) => { setPage(1); setSearch(event.target.value); }} /></label>
      <label>Account status<select value={active} onChange={(event) => { setPage(1); setActive(event.target.value); }}>
        <option value="">All accounts</option><option value="true">Active</option><option value="false">Inactive</option>
      </select></label>
    </section>
    <Alert error={data.error} retry={data.reload} />
    {edit && <UserForm key={edit === "new" ? edit : edit.id} user={edit === "new" ? null : edit}
      onClose={() => setEdit(null)} onSaved={() => { setEdit(null); data.reload(); }} />}
    <section className="surface table-panel">
      {!data.value && !data.error ? <p className="empty" role="status">Loading users…</p> : null}
      {data.value && data.value.items.length === 0 && <p className="empty">No users match your filters.</p>}
      {data.value && data.value.items.length > 0 && <div className="table-scroll"><table>
        <thead><tr><th scope="col">Email</th><th scope="col">Roles</th><th scope="col">Status</th>
          <th scope="col"><span className="sr-only">Actions</span></th></tr></thead>
        <tbody>{data.value.items.map((user) => <tr key={user.id}>
          <td><strong>{user.email}</strong></td><td>{user.roles.join(", ") || "—"}</td>
          <td><span className={`pill ${user.isActive ? "status-Approved" : "status-ExtractionFailed"}`}><span aria-hidden="true" />
            {user.isActive ? "Active" : "Inactive"}</span></td>
          <td><button className="secondary small" onClick={() => setEdit(user)} aria-label={`Edit user ${user.email}`}>Edit</button></td>
        </tr>)}</tbody>
      </table></div>}
      {data.value && <Pagination page={data.value} onPage={setPage} />}
    </section>
  </>;
}

function UserForm({ user, onClose, onSaved }: { user: DirectoryUser | null; onClose: () => void; onSaved: () => void }) {
  const [email, setEmail] = useState(user?.email ?? "");
  const [password, setPassword] = useState("");
  const [active, setActive] = useState(user?.isActive ?? true);
  const [selectedRoles, setSelectedRoles] = useState<Role[]>(() => [...user?.roles ?? []]);
  const [error, setError] = useState<unknown>(null);
  const [working, setWorking] = useState(false);

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setWorking(true);
    setError(null);
    try {
      if (user) {
        const patch: { isActive?: boolean; roles?: Role[] } = {};
        if (active !== user.isActive) patch.isActive = active;
        if ([...selectedRoles].sort().join() !== [...user.roles].sort().join()) patch.roles = selectedRoles;
        if (Object.keys(patch).length) await writeJson("/api/admin/users/" + user.id, "PATCH", patch);
      } else {
        await writeJson("/api/admin/users", "POST", { email, initialPassword: password, roles: selectedRoles });
      }
      onSaved();
    } catch (reason) { setError(reason); }
    finally { setWorking(false); }
  }

  return <section className="surface card">
    <h2>{user ? "Edit user access" : "New user"}</h2>
    <Alert error={error} />
    <form onSubmit={save}>
      <div className="form-grid">
        <label>Email address<input type="email" value={email} required readOnly={Boolean(user)}
          autoComplete="off" onChange={(event) => setEmail(event.target.value)} /></label>
        {!user && <label>Initial password<input type="password" value={password} required minLength={12} maxLength={1024}
          autoComplete="new-password" onChange={(event) => setPassword(event.target.value)} /></label>}
      </div>
      {user && <label className="check-label form-footer"><input type="checkbox" checked={active}
        onChange={(event) => setActive(event.target.checked)} />Active account</label>}
      <fieldset className="role-group"><legend>Roles</legend>
        <div className="actions">{roles.map((role) => <label className="check-label" key={role}>
          <input type="checkbox" checked={selectedRoles.includes(role)} onChange={(event) => {
            const checked = event.target.checked;
            setSelectedRoles((previous) => checked ? [...previous, role] : previous.filter((item) => item !== role));
          }} />{role}
        </label>)}</div>
      </fieldset>
      <div className="actions form-footer">
        <button type="submit" disabled={working || (active && selectedRoles.length === 0)}>{user ? "Save access" : "Create user"}</button>
        <button type="button" className="secondary" onClick={onClose}>Cancel</button>
      </div>
    </form>
  </section>;
}

export function Audit() {
  const [page, setPage] = useState(1);
  const [form, setForm] = useState({ from: "", through: "", actorId: "", entityType: "", entityId: "" });
  const [filter, setFilter] = useState(form);
  const data = useResource<Page<AuditEvent>>(query("/api/audit", {
    from: filter.from, to: addDays(filter.through, 1), actorId: filter.actorId.trim(),
    entityType: filter.entityType, entityId: filter.entityId.trim(), page,
  }));
  return <>
    <Heading title="Audit log" />
    <form className="surface filters" onSubmit={(event) => { event.preventDefault(); setPage(1); setFilter(form); }}>
      <label>From (UTC)<input type="date" value={form.from} onChange={(event) => setForm({ ...form, from: event.target.value })} /></label>
      <label>Through (UTC)<input type="date" min={form.from || undefined} value={form.through}
        onChange={(event) => setForm({ ...form, through: event.target.value })} /></label>
      <label>Actor ID<input value={form.actorId} placeholder="UUID" onChange={(event) => setForm({ ...form, actorId: event.target.value })} /></label>
      <label>Entity type<select value={form.entityType} onChange={(event) => setForm({ ...form, entityType: event.target.value })}>
        <option value="">All entities</option><option>Invoice</option><option>Supplier</option><option>User</option>
        <option value="ExportBatch">Export batch</option></select></label>
      <label>Entity ID<input value={form.entityId} placeholder="UUID" onChange={(event) => setForm({ ...form, entityId: event.target.value })} /></label>
      <button type="submit" className="secondary">Apply filters</button>
    </form>
    <Alert error={data.error} retry={data.reload} />
    <section className="surface table-panel">
      {!data.value && !data.error ? <p className="empty" role="status">Loading activity…</p> : null}
      {data.value && data.value.items.length === 0 && <p className="empty">No events match these filters.</p>}
      {data.value && data.value.items.length > 0 && <div className="table-scroll"><table>
        <thead><tr><th scope="col">Time</th><th scope="col">Action</th><th scope="col">Actor</th><th scope="col">Entity</th><th scope="col">Changes</th></tr></thead>
        <tbody>{data.value.items.map((entry) => <tr key={entry.id}>
          <td>{displayTimestamp(entry.occurredAt)}</td>
          <td><strong>{entry.action.replace(/([a-z])([A-Z])/g, "$1 $2")}</strong></td>
          <td title={entry.actorId ?? undefined}>{entry.actorId ? brief(entry.actorId) : entry.actorType}</td>
          <td title={entry.entityId}>{entry.entityType} <span className="muted">{brief(entry.entityId)}</span></td>
          <td><details><summary>View changes</summary><pre>{JSON.stringify(entry.changes, null, 2)}</pre></details></td>
        </tr>)}</tbody>
      </table></div>}
      {data.value && <Pagination page={data.value} onPage={setPage} />}
    </section>
  </>;
}
