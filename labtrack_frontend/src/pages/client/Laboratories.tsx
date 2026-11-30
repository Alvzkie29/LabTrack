import { useEffect, useMemo, useRef, useState } from "react";
import { useQueryClient } from "@tanstack/react-query";
import {
  Check, CircleAlert, FlaskConical, Loader2, Monitor, Pencil, Plus, Power, Search, X,
} from "lucide-react";
import { useRole } from "@/contexts/RoleContext";
import {
  addWorkstation, addWorkstationRange, createLaboratory, getAllLaboratories, getLabWorkstations,
  setLaboratoryActive, setWorkstationActive, updateLaboratory, updateWorkstation,
  type LaboratorySummary, type WorkstationEntry,
} from "@/api/laboratories";
import { ApiError } from "@/api/client";
import { snackbar } from "@/utils/snackbar";
import { Drawer } from "./makeup/Drawer";
import "./makeup-classes.css";
import "./laboratories.css";

type StatusFilter = "active" | "inactive" | "all";
const errText = (e: unknown, fallback: string) => (e instanceof ApiError ? e.message : fallback);

export function LaboratoriesPage() {
  const { role } = useRole();
  const allowed = role === "Custodian" || role === "Administrator";
  const queryClient = useQueryClient();

  const [labs, setLabs] = useState<LaboratorySummary[]>([]);
  const [state, setState] = useState<"loading" | "ready" | "error">("loading");
  const [search, setSearch] = useState("");
  const [filter, setFilter] = useState<StatusFilter>("active");
  const [editing, setEditing] = useState<LaboratorySummary | "new" | null>(null);
  const [pcsFor, setPcsFor] = useState<number | null>(null);
  const [busyId, setBusyId] = useState<number | null>(null);

  const load = () =>
    getAllLaboratories()
      .then((rows) => { setLabs(rows); setState("ready"); })
      .catch(() => setState((s) => (s === "ready" ? "ready" : "error")));

  /** Reloads this page and tells the other pages (lab pickers, Workstations) their lab lists changed. */
  const refresh = async () => {
    await load();
    void queryClient.invalidateQueries();
  };

  useEffect(() => { if (allowed) load(); }, [allowed]);

  const counts = useMemo(() => ({
    active: labs.filter((l) => l.isActive).length,
    inactive: labs.filter((l) => !l.isActive).length,
    all: labs.length,
  }), [labs]);

  const rows = useMemo(() => {
    const q = search.trim().toLowerCase();
    return labs.filter((l) =>
      (filter === "all" || (filter === "active") === l.isActive) &&
      (!q || l.roomCode.toLowerCase().includes(q) || l.name.toLowerCase().includes(q)));
  }, [labs, search, filter]);

  if (!allowed) {
    return <div className="py-24 text-center text-[13px]" style={{ color: "#57606a" }}>This page is only available to custodians and administrators.</div>;
  }

  const toggleLab = async (l: LaboratorySummary) => {
    if (l.isActive && !window.confirm(`Deactivate ${l.roomCode}? It will be hidden from schedules, reports and the PC Agent. Its history is kept and you can turn it back on.`)) return;
    setBusyId(l.labId);
    try {
      await setLaboratoryActive(l.labId, !l.isActive);
      snackbar.success(`${l.roomCode} ${l.isActive ? "deactivated" : "is active again"}.`);
      await refresh();
    } catch (e) {
      snackbar.error(errText(e, "Could not change the laboratory."));
    } finally {
      setBusyId(null);
    }
  };

  const pcsLab = pcsFor === null ? null : labs.find((l) => l.labId === pcsFor) ?? null;
  const hasFilters = search.trim() !== "" || filter !== "active";

  return (
    <div className="mk-page">
      <header className="mk-heading">
        <div>
          <p className="mk-eyebrow">ADMINISTRATION / LABORATORIES</p>
          <h1>Laboratories</h1>
          <p>Add computer laboratories and register the PCs in each one. A PC's identifier must match the one in its PC Agent config.</p>
        </div>
        <button type="button" className="mk-btn is-primary is-lg" onClick={() => setEditing("new")}>
          <Plus size={15} className="mk-gold" /> Add Laboratory
        </button>
      </header>

      <section className="mk-card">
        {state === "ready" && labs.length > 0 && (
          <div className="mk-toolbar">
            <label className="mk-search">
              <Search size={15} />
              <input type="search" value={search} onChange={(e) => setSearch(e.target.value)} placeholder="Search room code or name…" aria-label="Search laboratories" />
              {search && <button type="button" aria-label="Clear search" onClick={() => setSearch("")}><X size={13} /></button>}
            </label>
            <div className="mk-seg" role="group" aria-label="Status">
              {(["active", "inactive", "all"] as const).map((f) => (
                <button key={f} type="button" aria-pressed={filter === f} className={filter === f ? "is-on" : ""} onClick={() => setFilter(f)}>
                  {f === "active" ? "Active" : f === "inactive" ? "Deactivated" : "All"} <span>{counts[f]}</span>
                </button>
              ))}
            </div>
          </div>
        )}

        {state === "loading" ? (
          <div className="mk-skeleton" role="status">
            <span className="sr-only">Loading laboratories</span>
            {Array.from({ length: 3 }, (_, i) => <div key={i} aria-hidden="true"><span /><span /><span /><span /></div>)}
          </div>
        ) : state === "error" ? (
          <div className="mk-state" role="alert">
            <CircleAlert size={28} />
            <h3>Laboratories could not be loaded</h3>
            <p>This is a connection or server problem, not an empty list.</p>
            <button type="button" className="mk-btn" onClick={() => { setState("loading"); load(); }}>Try again</button>
          </div>
        ) : labs.length === 0 ? (
          <div className="mk-state">
            <span className="mk-state-icon"><FlaskConical size={24} /></span>
            <h3>No laboratories yet</h3>
            <p>Add a laboratory, then register its PCs so students can log in on them.</p>
          </div>
        ) : rows.length === 0 ? (
          <div className="mk-state">
            <Search size={24} />
            <h3>No matching laboratories</h3>
            <p>Try another room code or name, or another status.</p>
            {hasFilters && <button type="button" className="mk-btn" onClick={() => { setSearch(""); setFilter("all"); }}>Show all</button>}
          </div>
        ) : (
          <div className="mk-table-scroll">
            <table className="mk-table lb-table">
              <caption className="sr-only">Laboratories</caption>
              <thead>
                <tr>
                  <th scope="col">Room</th>
                  <th scope="col">Name</th>
                  <th scope="col">PCs in service</th>
                  <th scope="col">Classes this semester</th>
                  <th scope="col">Status</th>
                  <th scope="col"><span className="sr-only">Actions</span></th>
                </tr>
              </thead>
              <tbody>
                {rows.map((l) => {
                  const pct = l.capacity > 0 ? Math.min(100, Math.round((l.workstationCount / l.capacity) * 100)) : 0;
                  return (
                    <tr key={l.labId} className={pcsFor === l.labId ? "is-selected" : l.isActive ? "" : "lb-off"}
                      onClick={(e) => { if (!(e.target as HTMLElement).closest("button,a")) setPcsFor(l.labId); }}>
                      <td><span className="mk-lab">{l.roomCode}</span></td>
                      <td><span className="lb-name">{l.name}</span></td>
                      <td>
                        <span className="lb-count"><b>{l.workstationCount}</b> of {l.capacity}</span>
                        <span className="lb-bar" aria-hidden="true"><span style={{ width: `${pct}%` }} /></span>
                        {!!l.inactiveWorkstationCount && <small>{l.inactiveWorkstationCount} out of service</small>}
                      </td>
                      <td>{l.classCount ? <span>{l.classCount}</span> : <span className="mk-muted">None</span>}</td>
                      <td>
                        <span className={`mk-badge ${l.isActive ? "is-ok" : ""}`}>{l.isActive ? "Active" : "Deactivated"}</span>
                      </td>
                      <td className="mk-actions">
                        <button type="button" className="mk-icon-btn" title="Manage PCs" aria-label={`Manage PCs in ${l.roomCode}`} onClick={() => setPcsFor(l.labId)}>
                          <Monitor size={15} />
                        </button>
                        <button type="button" className="mk-icon-btn" title="Edit" aria-label={`Edit ${l.roomCode}`} onClick={() => setEditing(l)}>
                          <Pencil size={15} />
                        </button>
                        <button type="button" className={`mk-icon-btn ${l.isActive ? "is-danger" : ""}`}
                          title={l.isActive ? "Deactivate" : "Turn back on"} aria-label={`${l.isActive ? "Deactivate" : "Turn back on"} ${l.roomCode}`}
                          disabled={busyId === l.labId} onClick={() => toggleLab(l)}>
                          {busyId === l.labId ? <Loader2 size={15} className="mk-spin" /> : <Power size={15} />}
                        </button>
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        )}
        {state === "ready" && labs.length > 0 && (
          <footer className="mk-card-foot">
            Showing {rows.length} of {labs.length}. Deactivated labs are hidden from the other pages; their attendance history is kept.
          </footer>
        )}
      </section>

      {editing && (
        <LabForm
          lab={editing === "new" ? null : editing}
          onClose={() => setEditing(null)}
          onSaved={async (saved, isNew) => {
            setEditing(null);
            await refresh();
            if (isNew) setPcsFor(saved.labId); // straight on to registering its PCs
          }}
        />
      )}

      {pcsLab && !editing && (
        <PcsDrawer lab={pcsLab} onClose={() => setPcsFor(null)} onChanged={refresh} />
      )}
    </div>
  );
}

/* ── Add / edit a laboratory ───────────────────────────── */

function LabForm({ lab, onClose, onSaved }: {
  lab: LaboratorySummary | null;
  onClose: () => void;
  onSaved: (saved: LaboratorySummary, isNew: boolean) => void | Promise<void>;
}) {
  const [name, setName] = useState(lab?.name ?? "");
  const [room, setRoom] = useState(lab?.roomCode ?? "");
  const [capacity, setCapacity] = useState(lab ? String(lab.capacity) : "40");
  const [busy, setBusy] = useState(false);
  const busyRef = useRef(false);
  const [error, setError] = useState<string | null>(null);

  const cap = Number(capacity);
  const capBad = capacity !== "" && (!Number.isInteger(cap) || cap < 1 || cap > 200);
  const capTooLow = !!lab && Number.isInteger(cap) && cap < lab.workstationCount;
  const missing = [!name.trim() && "name", !room.trim() && "room code", (capacity === "" || capBad) && "capacity"].filter(Boolean) as string[];
  const ready = missing.length === 0 && !capTooLow;

  const submit = async () => {
    if (!ready || busyRef.current) return;
    busyRef.current = true;
    setBusy(true); setError(null);
    try {
      const body = { name: name.trim(), roomCode: room.trim().toUpperCase(), capacity: cap };
      const saved = lab ? await updateLaboratory(lab.labId, body) : await createLaboratory(body);
      snackbar.success(lab ? `${saved.roomCode} saved.` : `${saved.roomCode} added. Now register its PCs.`);
      await onSaved(saved, !lab);
    } catch (e) {
      setError(errText(e, "Could not save the laboratory."));
    } finally {
      busyRef.current = false;
      setBusy(false);
    }
  };

  const footer = (
    <div className="mk-form-foot">
      {error && <p className="mk-alert is-error" role="alert"><CircleAlert size={14} /> {error}</p>}
      <div className="mk-form-actions">
        <span className="mk-missing" aria-live="polite">{missing.length > 0 && `Still needed: ${missing.join(", ")}`}</span>
        <button type="button" className="mk-btn" onClick={onClose} disabled={busy}>Cancel</button>
        <button type="button" className="mk-btn is-primary" onClick={submit} disabled={!ready || busy}>
          {busy ? <Loader2 size={14} className="mk-spin" /> : <Check size={14} />}
          {lab ? "Save changes" : "Add laboratory"}
        </button>
      </div>
    </div>
  );

  return (
    <Drawer title={lab ? `Edit ${lab.roomCode}` : "New laboratory"} eyebrow="Laboratories" onClose={onClose} locked={busy} footer={footer}>
      <form className="mk-step" onSubmit={(e) => { e.preventDefault(); void submit(); }}>
        <div className="mk-grid-2">
          <label className="mk-field">
            <span className="mk-label">Room code</span>
            <input data-autofocus value={room} maxLength={20} onChange={(e) => setRoom(e.target.value.toUpperCase())} placeholder="CL3" className="mk-mono" />
            <span className="mk-field-help">Shown on schedules and reports.</span>
          </label>
          <label className="mk-field">
            <span className="mk-label">Capacity <em>(PCs)</em></span>
            <input type="number" inputMode="numeric" min={1} max={200} value={capacity} onChange={(e) => setCapacity(e.target.value)}
              className={capBad || capTooLow ? "is-invalid" : ""} aria-invalid={capBad || capTooLow} />
            {capBad ? <span className="mk-field-error">Enter a whole number from 1 to 200.</span>
              : capTooLow ? <span className="mk-field-error">It has {lab!.workstationCount} PCs in service, so it can't be lower.</span>
              : <span className="mk-field-help">The most PCs it can hold.</span>}
          </label>
        </div>
        <label className="mk-field">
          <span className="mk-label">Name</span>
          <input value={name} maxLength={100} onChange={(e) => setName(e.target.value)} placeholder="Computer Laboratory 3" />
        </label>
        <button type="submit" hidden aria-hidden="true" tabIndex={-1} />
      </form>
    </Drawer>
  );
}

/* ── A lab's PCs ───────────────────────────────────────── */

function PcsDrawer({ lab, onClose, onChanged }: {
  lab: LaboratorySummary;
  onClose: () => void;
  onChanged: () => Promise<void>;
}) {
  const [pcs, setPcs] = useState<WorkstationEntry[]>([]);
  const [state, setState] = useState<"loading" | "ready" | "error">("loading");
  const [busy, setBusy] = useState(false);
  const busyRef = useRef(false);
  const [error, setError] = useState<string | null>(null);
  const [mode, setMode] = useState<"one" | "range">("one");
  const [editId, setEditId] = useState<number | null>(null);

  // Add one
  const [pcId, setPcId] = useState("");
  const [seat, setSeat] = useState("");
  // Add a range
  const [prefix, setPrefix] = useState(`${lab.roomCode}-PC`);
  const [from, setFrom] = useState("1");
  const [to, setTo] = useState(String(lab.capacity));
  // Edit
  const [editPc, setEditPc] = useState("");
  const [editSeat, setEditSeat] = useState("");

  const load = () =>
    getLabWorkstations(lab.labId)
      .then((rows) => { setPcs(rows); setState("ready"); })
      .catch(() => setState((s) => (s === "ready" ? "ready" : "error")));

  useEffect(() => { load(); }, [lab.labId]);

  const inService = pcs.filter((p) => p.isActive).length;
  const full = inService >= lab.capacity;

  /** Runs one change, then reloads the list and the page. Errors show at the top of the drawer. */
  const run = async (work: () => Promise<string | void>) => {
    if (busyRef.current) return false;
    busyRef.current = true;
    setBusy(true); setError(null);
    try {
      const msg = await work();
      if (msg) snackbar.success(msg);
      await load();
      await onChanged();
      return true;
    } catch (e) {
      setError(errText(e, "Could not save the change."));
      return false;
    } finally {
      busyRef.current = false;
      setBusy(false);
    }
  };

  const addOne = async () => {
    const ok = await run(async () => {
      const w = await addWorkstation(lab.labId, pcId.trim().toUpperCase(), seat.trim().toUpperCase());
      return `${w.pcIdentifier} registered.`;
    });
    if (ok) { setPcId(""); setSeat(""); }
  };

  const addRange = () => run(async () => {
    const r = await addWorkstationRange(lab.labId, prefix.trim().toUpperCase(), Number(from), Number(to));
    return r.added === 0 ? "Those PCs are already registered." : `${r.added} PC${r.added === 1 ? "" : "s"} registered${r.skipped ? `, ${r.skipped} already existed` : ""}.`;
  });

  const saveEdit = async (w: WorkstationEntry) => {
    const ok = await run(async () => {
      await updateWorkstation(w.workstationId, editPc.trim().toUpperCase(), editSeat.trim().toUpperCase());
      return "PC saved.";
    });
    if (ok) setEditId(null);
  };

  const toggle = (w: WorkstationEntry) => {
    if (w.isActive && !window.confirm(`Take ${w.pcIdentifier} out of service? Students won't be able to log in on it until it's turned back on.`)) return;
    void run(async () => {
      await setWorkstationActive(w.workstationId, !w.isActive);
      return `${w.pcIdentifier} ${w.isActive ? "taken out of service" : "back in service"}.`;
    });
  };

  const rangeFrom = Number(from), rangeTo = Number(to);
  const rangeOk = prefix.trim() !== "" && Number.isInteger(rangeFrom) && Number.isInteger(rangeTo) && rangeFrom >= 1 && rangeTo >= rangeFrom && rangeTo <= 999;
  const width = Math.max(2, String(rangeTo || 0).length);
  const sample = (n: number) => `${prefix.trim().toUpperCase()}${String(n).padStart(width, "0")}`;

  return (
    <Drawer
      title={`${lab.roomCode} PCs`}
      eyebrow="Laboratories"
      subtitle={<>{lab.name} · <b>{inService}</b> of {lab.capacity} in service</>}
      onClose={onClose}
      locked={busy}
      wide
    >
      {error && <p className="mk-alert is-error" role="alert"><CircleAlert size={14} /> {error}</p>}

      {!lab.isActive ? (
        <p className="mk-hint">This laboratory is deactivated. Turn it back on to register PCs.</p>
      ) : (
        <section className="mk-step">
          <div className="lb-step-head">
            <h3 className="mk-h3-plain">Register PCs</h3>
            <div className="mk-seg" role="group" aria-label="How many">
              <button type="button" aria-pressed={mode === "one"} className={mode === "one" ? "is-on" : ""} onClick={() => setMode("one")}>One PC</button>
              <button type="button" aria-pressed={mode === "range"} className={mode === "range" ? "is-on" : ""} onClick={() => setMode("range")}>A numbered range</button>
            </div>
          </div>

          {full ? (
            <p className="mk-hint">{lab.roomCode} is at its capacity of {lab.capacity}. Edit the laboratory to raise it before adding more.</p>
          ) : mode === "one" ? (
            <form className="lb-add" onSubmit={(e) => { e.preventDefault(); if (pcId.trim() && seat.trim()) void addOne(); }}>
              <label className="mk-field">
                <span className="mk-label">PC identifier</span>
                <input value={pcId} maxLength={100} onChange={(e) => setPcId(e.target.value.toUpperCase())} placeholder={`${lab.roomCode}-PC07`} className="mk-mono" />
              </label>
              <label className="mk-field">
                <span className="mk-label">Seat label</span>
                <input value={seat} maxLength={20} onChange={(e) => setSeat(e.target.value.toUpperCase())} placeholder="PC-07" className="mk-mono" />
              </label>
              <button type="submit" className="mk-btn is-primary" disabled={busy || !pcId.trim() || !seat.trim()}>
                {busy ? <Loader2 size={14} className="mk-spin" /> : <Plus size={14} />} Add
              </button>
            </form>
          ) : (
            <form onSubmit={(e) => { e.preventDefault(); if (rangeOk) void addRange(); }}>
              <div className="lb-add lb-add-range">
                <label className="mk-field">
                  <span className="mk-label">Identifier prefix</span>
                  <input value={prefix} maxLength={90} onChange={(e) => setPrefix(e.target.value.toUpperCase())} className="mk-mono" />
                </label>
                <label className="mk-field">
                  <span className="mk-label">From</span>
                  <input type="number" min={1} max={999} value={from} onChange={(e) => setFrom(e.target.value)} />
                </label>
                <label className="mk-field">
                  <span className="mk-label">To</span>
                  <input type="number" min={1} max={999} value={to} onChange={(e) => setTo(e.target.value)} />
                </label>
                <button type="submit" className="mk-btn is-primary" disabled={busy || !rangeOk}>
                  {busy ? <Loader2 size={14} className="mk-spin" /> : <Plus size={14} />} Add
                </button>
              </div>
              <p className="mk-field-help lb-sample">
                {rangeOk
                  ? <>Adds <span className="mk-mono">{sample(rangeFrom)}</span> to <span className="mk-mono">{sample(rangeTo)}</span>, seats <span className="mk-mono">PC-{String(rangeFrom).padStart(width, "0")}</span> to <span className="mk-mono">PC-{String(rangeTo).padStart(width, "0")}</span>. Ones already registered are skipped.</>
                  : "Enter a prefix and a range like 1 to 40."}
              </p>
            </form>
          )}
        </section>
      )}

      <section className="mk-step lb-pcs">
        <h3 className="mk-h3-plain">Registered PCs <span className="lb-pill">{pcs.length}</span></h3>
        {state === "loading" ? (
          <p className="mk-muted">Loading PCs…</p>
        ) : state === "error" ? (
          <p className="mk-alert is-error"><CircleAlert size={14} /> The PCs could not be loaded. <button type="button" className="mk-link" onClick={() => { setState("loading"); load(); }}>Try again</button></p>
        ) : pcs.length === 0 ? (
          <p className="mk-muted">No PCs registered yet. Add them above; each one's identifier goes into its PC Agent config.</p>
        ) : (
          <table className="lb-pc-table">
            <thead>
              <tr><th scope="col">Seat</th><th scope="col">PC identifier</th><th scope="col">Status</th><th scope="col"><span className="sr-only">Actions</span></th></tr>
            </thead>
            <tbody>
              {pcs.map((w) => editId === w.workstationId ? (
                <tr key={w.workstationId} className="is-editing">
                  <td><input aria-label="Seat label" value={editSeat} maxLength={20} onChange={(e) => setEditSeat(e.target.value.toUpperCase())} className="mk-mono" data-autofocus /></td>
                  <td><input aria-label="PC identifier" value={editPc} maxLength={100} onChange={(e) => setEditPc(e.target.value.toUpperCase())} className="mk-mono"
                    onKeyDown={(e) => { if (e.key === "Enter") void saveEdit(w); }} /></td>
                  <td colSpan={2} className="lb-row-actions">
                    <button type="button" className="mk-btn" onClick={() => setEditId(null)} disabled={busy}>Cancel</button>
                    <button type="button" className="mk-btn is-primary" onClick={() => saveEdit(w)} disabled={busy || !editPc.trim() || !editSeat.trim()}>
                      {busy ? <Loader2 size={14} className="mk-spin" /> : <Check size={14} />} Save
                    </button>
                  </td>
                </tr>
              ) : (
                <tr key={w.workstationId} className={w.isActive ? "" : "lb-off"}>
                  <td className="mk-mono">{w.seatLabel}</td>
                  <td className="mk-mono">{w.pcIdentifier}</td>
                  <td><span className={`mk-badge ${w.isActive ? "is-ok" : ""}`}>{w.isActive ? "In service" : "Out of service"}</span></td>
                  <td className="lb-row-actions">
                    <button type="button" className="mk-icon-btn" title="Edit" aria-label={`Edit ${w.pcIdentifier}`} disabled={busy}
                      onClick={() => { setEditId(w.workstationId); setEditPc(w.pcIdentifier); setEditSeat(w.seatLabel); setError(null); }}>
                      <Pencil size={14} />
                    </button>
                    <button type="button" className={`mk-icon-btn ${w.isActive ? "is-danger" : ""}`} title={w.isActive ? "Take out of service" : "Put back in service"}
                      aria-label={`${w.isActive ? "Take out of service" : "Put back in service"} ${w.pcIdentifier}`} disabled={busy} onClick={() => toggle(w)}>
                      <Power size={14} />
                    </button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </section>
    </Drawer>
  );
}
