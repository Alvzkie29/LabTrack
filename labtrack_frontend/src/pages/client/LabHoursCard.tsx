import { useMemo, useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { AlertTriangle, Clock3, Loader2, RotateCcw, Search, ShieldCheck } from "lucide-react";
import { getLabHours, saveLabHours, type LabHoursSettings } from "@/api/labHours";
import { ApiError } from "@/api/client";
import { snackbar } from "@/utils/snackbar";
import { Dialog, DialogContent, DialogDescription, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import "./lab-hours.css";

const fmt = (n: number) => (Number.isInteger(n) ? String(n) : n.toFixed(1));
const termLabel = (weeks: number) => (weeks >= 18 ? "Semester" : weeks > 0 ? `${weeks}-week term` : "No term set");

/**
 * Lab hours a week behind each subject's required hours (required = hours a week × term weeks).
 * Administrator and Custodian only; saving asks for their password again.
 */
export function LabHoursCard() {
  const queryClient = useQueryClient();
  const query = useQuery({ queryKey: ["settings", "lab-hours"], queryFn: getLabHours, staleTime: 30_000 });
  const data = query.data;

  // Edits on top of the saved values; empty means "as saved".
  const [defaultDraft, setDefaultDraft] = useState<string | null>(null);
  const [subjectDrafts, setSubjectDrafts] = useState<Record<number, string>>({});
  const [applyAll, setApplyAll] = useState(false);
  const [search, setSearch] = useState("");
  const [confirmOpen, setConfirmOpen] = useState(false);

  const defaultValue = defaultDraft ?? (data ? String(data.defaultHoursPerWeek) : "");
  const defaultNumber = Number(defaultValue);
  const valid = (n: number) => !!data && Number.isFinite(n) && n >= data.minHoursPerWeek && n <= data.maxHoursPerWeek && Math.round(n * 2) === n * 2;

  const rows = useMemo(() => (data?.subjects ?? []).map((s) => {
    const draft = subjectDrafts[s.subjectId];
    const hours = applyAll ? defaultNumber : draft !== undefined ? Number(draft) : s.hoursPerWeek;
    return { ...s, draft, hours, newRequired: hours * s.termWeeks, changed: valid(hours) && hours * s.termWeeks !== s.requiredHours };
  }), [data, subjectDrafts, applyAll, defaultNumber]); // eslint-disable-line react-hooks/exhaustive-deps

  const changedRows = rows.filter((r) => r.changed);
  const invalidRow = rows.find((r) => !applyAll && r.draft !== undefined && !valid(r.hours));
  const defaultChanged = !!data && valid(defaultNumber) && defaultNumber !== data.defaultHoursPerWeek;
  const dirty = defaultChanged || changedRows.length > 0;
  const affectedClasses = changedRows.reduce((sum, r) => sum + r.classesThisSemester, 0);
  const canSave = !!data && dirty && valid(defaultNumber) && !invalidRow;

  const shown = rows.filter((r) => {
    const q = search.trim().toLowerCase();
    return !q || r.code.toLowerCase().includes(q) || r.title.toLowerCase().includes(q);
  });

  const reset = () => { setDefaultDraft(null); setSubjectDrafts({}); setApplyAll(false); };

  return (
    <section className="st-card lh-card" aria-labelledby="st-lab-hours">
      <div className="st-card-head">
        <h2 id="st-lab-hours"><Clock3 size={15} /> Required lab hours</h2>
        <span className="st-tag"><ShieldCheck size={11} /> Administrator and Custodian · password needed</span>
      </div>
      <p className="lh-intro">
        A subject's required hours = lab hours a week × its term weeks. They decide whether a class is Compliant (100%),
        At risk (75%) or Non-compliant. Changes apply to the active semester; past semesters keep the hours they were judged on.
      </p>

      {query.isPending ? <p className="lh-state"><Loader2 size={14} className="st-spin" /> Loading lab hours…</p>
        : query.isError ? <p className="st-alert is-error" role="alert"><AlertTriangle size={14} /> {query.error instanceof ApiError ? query.error.message : "Lab hours could not be loaded."}</p>
        : data && <>
          <div className="lh-default">
            <label className="st-field">
              <span>Default lab hours a week</span>
              <input type="number" inputMode="decimal" min={data.minHoursPerWeek} max={data.maxHoursPerWeek} step={0.5}
                value={defaultValue} onChange={(e) => setDefaultDraft(e.target.value)} aria-invalid={!valid(defaultNumber)}
                className={valid(defaultNumber) ? "" : "is-invalid"} />
            </label>
            <div className="lh-preview" aria-live="polite">
              {valid(defaultNumber)
                ? <><span>Semester (18 weeks): <b>{fmt(defaultNumber * 18)} h</b> · Term (9 weeks): <b>{fmt(defaultNumber * 9)} h</b></span>
                  <small>Used for subjects created from now on, including the schedule import. CHED minimum: 1 lab unit = 3 contact hours a week (54 h a semester). Scheduling more, such as 2 sessions × 2 hours, is a buffer above it.</small></>
                : <span className="lh-err">Use {data.minHoursPerWeek} to {data.maxHoursPerWeek} hours, in half-hour steps.</span>}
            </div>
          </div>
          {data.isSaved && data.updatedAt && (
            <p className="st-note">Last changed {new Date(/(?:Z|[+-]\d{2}:?\d{2})$/i.test(data.updatedAt) ? data.updatedAt : `${data.updatedAt}Z`).toLocaleString()}{data.updatedBy ? ` by ${data.updatedBy}` : ""}.</p>
          )}

          <label className="lh-apply">
            <input type="checkbox" checked={applyAll} onChange={(e) => setApplyAll(e.target.checked)} />
            Give every subject the default ({valid(defaultNumber) ? `${fmt(defaultNumber)} h a week` : "—"})
          </label>

          <div className="lh-table-head">
            <p className="st-group-label">Subjects <span>{data.subjects.length}</span></p>
            <label className="lh-search"><Search size={13} />
              <input type="search" placeholder="Search code or title…" value={search} onChange={(e) => setSearch(e.target.value)} aria-label="Search subjects" />
            </label>
          </div>
          <div className="lh-table-wrap">
            <table className="lh-table">
              <thead><tr><th>Subject</th><th>Term</th><th>Hours a week</th><th>Required hours</th><th>Classes this semester</th></tr></thead>
              <tbody>
                {shown.map((r) => (
                  <tr key={r.subjectId} className={r.changed ? "is-changed" : ""}>
                    <td><b>{r.code}</b><span>{r.title}</span></td>
                    <td>{termLabel(r.termWeeks)}</td>
                    <td>
                      <input type="number" inputMode="decimal" step={0.5} min={data.minHoursPerWeek} max={data.maxHoursPerWeek}
                        disabled={applyAll} aria-label={`Hours a week for ${r.code}`}
                        className={!applyAll && r.draft !== undefined && !valid(r.hours) ? "is-invalid" : ""}
                        value={applyAll ? (valid(defaultNumber) ? defaultNumber : "") : r.draft ?? r.hoursPerWeek}
                        onChange={(e) => setSubjectDrafts((d) => ({ ...d, [r.subjectId]: e.target.value }))} />
                    </td>
                    <td>{r.changed ? <><s>{fmt(r.requiredHours)}</s> → <b>{fmt(r.newRequired)} h</b></> : `${fmt(r.requiredHours)} h`}</td>
                    <td>{r.classesThisSemester}</td>
                  </tr>
                ))}
                {shown.length === 0 && <tr><td colSpan={5} className="lh-empty">No subjects match “{search}”.</td></tr>}
              </tbody>
            </table>
          </div>

          {invalidRow && <p className="st-alert is-error" role="alert"><AlertTriangle size={14} /> {invalidRow.code}: use {data.minHoursPerWeek} to {data.maxHoursPerWeek} hours a week, in half-hour steps.</p>}
          <div className="st-actions">
            <span className="lh-summary">
              {dirty ? `${changedRows.length} subject${changedRows.length === 1 ? "" : "s"} change · ${affectedClasses} class${affectedClasses === 1 ? "" : "es"} this semester recomputed` : "No changes"}
            </span>
            <button type="button" className="st-link" onClick={reset} disabled={!dirty && defaultDraft === null && !applyAll}><RotateCcw size={13} /> Undo changes</button>
            <button type="button" className="st-btn is-primary" disabled={!canSave} onClick={() => setConfirmOpen(true)}>
              <ShieldCheck size={14} /> Save lab hours
            </button>
          </div>

          <ConfirmDialog open={confirmOpen} onOpenChange={setConfirmOpen} data={data}
            summary={{ defaultHoursPerWeek: defaultNumber, subjects: changedRows.length, classes: affectedClasses }}
            onSave={async (password) => {
              const result = await saveLabHours({
                password, defaultHoursPerWeek: defaultNumber, applyDefaultToAllSubjects: applyAll,
                subjects: applyAll ? [] : changedRows.map((r) => ({ subjectId: r.subjectId, hoursPerWeek: r.hours })),
              });
              reset();
              await queryClient.invalidateQueries({ queryKey: ["settings", "lab-hours"] });
              // Compliance figures changed everywhere.
              void queryClient.invalidateQueries();
              snackbar.success(`Lab hours saved. ${result.subjectsChanged} subject(s) updated; ${result.classesChangedStatus} class(es) changed compliance status.`);
            }} />
        </>}
    </section>
  );
}

function ConfirmDialog({ open, onOpenChange, data, summary, onSave }: {
  open: boolean; onOpenChange: (open: boolean) => void; data: LabHoursSettings;
  summary: { defaultHoursPerWeek: number; subjects: number; classes: number };
  onSave: (password: string) => Promise<void>;
}) {
  const [password, setPassword] = useState("");
  const mutation = useMutation({ mutationFn: onSave, onSuccess: () => { setPassword(""); onOpenChange(false); } });
  const error = mutation.error instanceof ApiError ? mutation.error.message : mutation.error ? "The lab hours could not be saved." : null;

  return (
    <Dialog open={open} onOpenChange={(o) => { if (!mutation.isPending) { onOpenChange(o); if (!o) { setPassword(""); mutation.reset(); } } }}>
      <DialogContent className="lh-dialog">
        <DialogHeader>
          <DialogTitle>Confirm with your password</DialogTitle>
          <DialogDescription>
            Required lab hours decide every class's compliance status. Enter your password to save this change.
          </DialogDescription>
        </DialogHeader>
        <ul className="lh-confirm-list">
          <li>Default: <b>{fmt(summary.defaultHoursPerWeek)} hours a week</b>{summary.defaultHoursPerWeek !== data.defaultHoursPerWeek ? ` (was ${fmt(data.defaultHoursPerWeek)})` : ""}</li>
          <li><b>{summary.subjects}</b> subject{summary.subjects === 1 ? "" : "s"} get new required hours</li>
          <li><b>{summary.classes}</b> class{summary.classes === 1 ? "" : "es"} in the active semester are recomputed</li>
          <li>The change is recorded in the audit log under your name.</li>
        </ul>
        <form onSubmit={(e) => { e.preventDefault(); if (password) mutation.mutate(password); }} className="lh-confirm-form">
          <label className="lh-field">
            <span>Your password</span>
            <input type="password" autoComplete="current-password" autoFocus value={password} onChange={(e) => setPassword(e.target.value)} />
          </label>
          {error && <p className="lh-dialog-error" role="alert"><AlertTriangle size={14} /> {error}</p>}
          <div className="lh-dialog-actions">
            <button type="button" className="lh-btn" onClick={() => onOpenChange(false)} disabled={mutation.isPending}>Cancel</button>
            <button type="submit" className="lh-btn is-primary" disabled={!password || mutation.isPending}>
              {mutation.isPending ? <Loader2 size={14} className="lh-spin" /> : <ShieldCheck size={14} />} {mutation.isPending ? "Saving…" : "Confirm and save"}
            </button>
          </div>
        </form>
      </DialogContent>
    </Dialog>
  );
}
