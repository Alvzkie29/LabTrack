import { useEffect, useMemo, useRef, useState } from "react";
import { Link } from "react-router-dom";
import { ArrowRightLeft, CalendarClock, CircleAlert, DoorOpen, FileWarning, Search, Shuffle, Trash2, X } from "lucide-react";
import { useRole } from "@/contexts/RoleContext";
import { getCourseSections, type CourseSectionSummary } from "@/api/courseSections";
import { getLaboratories, type LaboratorySummary } from "@/api/laboratories";
import {
  createLabReassignment, deleteLabReassignment, getLabReassignments, getReassignmentFaculty,
  type FacultyOption, type LabReassignment, type NewLabReassignment, type ReassignmentKindName,
} from "@/api/labReassignments";
import { ApiError } from "@/api/client";
import { snackbar } from "@/utils/snackbar";
import { ReassignForm } from "./reassign/ReassignForm";
import { SessionBadge } from "./makeup/SessionBadge";
import { dateLabel, durationText, timeLabel } from "./makeup/timeSlots";
import "./makeup-classes.css";
import "./lab-reassignments.css";

const KIND_LABEL: Record<ReassignmentKindName, string> = {
  RoomChange: "Room change",
  MakeUp: "Make-up class",
  VacantUse: "Vacant use",
};
const KIND_ICON = { RoomChange: ArrowRightLeft, MakeUp: CalendarClock, VacantUse: DoorOpen } as const;

type KindFilter = "all" | ReassignmentKindName;

export function LabReassignmentsPage() {
  const { role } = useRole();
  const allowed = role === "Custodian" || role === "Administrator" || role === "LabAssistant";

  const [list, setList] = useState<LabReassignment[]>([]);
  const [listState, setListState] = useState<"loading" | "ready" | "error">("loading");
  const [sections, setSections] = useState<CourseSectionSummary[]>([]);
  const [sectionsFailed, setSectionsFailed] = useState(false);
  const [labs, setLabs] = useState<LaboratorySummary[]>([]);
  const [faculty, setFaculty] = useState<FacultyOption[]>([]);

  const [showForm, setShowForm] = useState(false);
  const [busy, setBusy] = useState(false);
  const busyRef = useRef(false);
  const [formError, setFormError] = useState<string | null>(null);
  const [search, setSearch] = useState("");
  const [kindFilter, setKindFilter] = useState<KindFilter>("all");

  const load = () =>
    getLabReassignments()
      .then((rows) => { setList(rows); setListState("ready"); })
      .catch(() => setListState((s) => (s === "ready" ? "ready" : "error")));

  useEffect(() => {
    if (!allowed) return;
    load();
    getCourseSections().then((s) => { setSections(s); setSectionsFailed(false); }).catch(() => { setSections([]); setSectionsFailed(true); });
    getLaboratories().then((l) => setLabs(l.filter((x) => x.isActive))).catch(() => setLabs([]));
    getReassignmentFaculty().then(setFaculty).catch(() => setFaculty([]));
  }, [allowed]);

  const counts = useMemo(() => {
    const c: Record<KindFilter, number> = { all: list.length, RoomChange: 0, MakeUp: 0, VacantUse: 0 };
    for (const r of list) c[r.kind]++;
    return c;
  }, [list]);

  const rows = useMemo(() => {
    const q = search.trim().toLowerCase();
    return list.filter((r) =>
      (kindFilter === "all" || r.kind === kindFilter) &&
      (!q || [r.sectionCode, r.subjectCode, r.subjectTitle, r.faculty, r.roomCode, r.releasedSectionCode, r.releasedFaculty, r.reason, r.createdBy]
        .some((v) => (v ?? "").toLowerCase().includes(q))));
  }, [list, search, kindFilter]);

  if (!allowed) {
    return <div className="py-24 text-center text-[13px]" style={{ color: "#57606a" }}>This page is only available to staff.</div>;
  }

  const save = async (p: NewLabReassignment) => {
    if (busyRef.current) return;
    busyRef.current = true;
    setBusy(true); setFormError(null);
    try {
      const res = await createLabReassignment(p);
      const lab = labs.find((l) => l.labId === p.labId);
      snackbar.success(res.makeUpId
        ? `Saved. The make-up class in ${lab?.roomCode ?? "the lab"} is open on the PC Agent now. Attach the approved request on Make-up Classes.`
        : `Saved. ${lab?.roomCode ?? "The lab"} is lent for ${timeLabel(p.startTime)} – ${timeLabel(p.endTime)}.`);
      setShowForm(false);
      await load();
    } catch (e) {
      setFormError(e instanceof ApiError ? e.message : "Could not save the reassignment.");
    } finally {
      busyRef.current = false;
      setBusy(false);
    }
  };

  const remove = async (r: LabReassignment) => {
    if (busyRef.current) return;
    const extra = r.releasedSectionCode ? ` Class ${r.releasedSectionCode} gets its slot back.` : "";
    if (!window.confirm(`Remove this ${KIND_LABEL[r.kind].toLowerCase()} in ${r.roomCode} on ${dateLabel(r.date)}?${extra}`)) return;
    busyRef.current = true;
    setBusy(true);
    try {
      await deleteLabReassignment(r.reassignmentId);
      snackbar.success("Reassignment removed.");
      await load();
    } catch (e) {
      snackbar.error(e instanceof ApiError ? e.message : "Could not remove it.");
    } finally {
      busyRef.current = false;
      setBusy(false);
    }
  };

  return (
    <div className="mk-page">
      <header className="mk-heading">
        <div>
          <p className="mk-eyebrow">CLASS OPERATIONS / LAB REASSIGNMENTS</p>
          <h1>Lab Reassignments</h1>
          <p>Faculty using a lab they weren't scheduled in, allowed on the spot because it was free or its scheduled class didn't show up.</p>
        </div>
        <button type="button" className="mk-btn is-primary is-lg" onClick={() => { setShowForm(true); setFormError(null); }}>
          <Shuffle size={15} className="mk-gold" /> Lend a Lab
        </button>
      </header>

      <section className="mk-card">
        {listState === "ready" && list.length > 0 && (
          <div className="mk-toolbar">
            <label className="mk-search">
              <Search size={15} />
              <input type="search" value={search} onChange={(e) => setSearch(e.target.value)} placeholder="Search class, faculty, lab or reason…" aria-label="Search reassignments" />
              {search && <button type="button" aria-label="Clear search" onClick={() => setSearch("")}><X size={13} /></button>}
            </label>
            <div className="mk-seg" role="group" aria-label="Type of use">
              {(["all", "RoomChange", "MakeUp", "VacantUse"] as KindFilter[]).map((k) => (
                <button key={k} type="button" aria-pressed={kindFilter === k} className={kindFilter === k ? "is-on" : ""} onClick={() => setKindFilter(k)}>
                  {k === "all" ? "All" : KIND_LABEL[k]} <span>{counts[k]}</span>
                </button>
              ))}
            </div>
          </div>
        )}

        {listState === "loading" ? (
          <div className="mk-skeleton" role="status">
            <span className="sr-only">Loading reassignments</span>
            {Array.from({ length: 4 }, (_, i) => <div key={i} aria-hidden="true"><span /><span /><span /><span /></div>)}
          </div>
        ) : listState === "error" ? (
          <div className="mk-state" role="alert">
            <CircleAlert size={28} />
            <h3>Reassignments could not be loaded</h3>
            <p>This is a connection or server problem, not an empty list.</p>
            <button type="button" className="mk-btn" onClick={() => { setListState("loading"); load(); }}>Try again</button>
          </div>
        ) : list.length === 0 ? (
          <div className="mk-state">
            <span className="mk-state-icon"><Shuffle size={24} /></span>
            <h3>No lab reassignments this semester</h3>
            <p>When a faculty member uses a lab that isn't theirs because nobody is using it, record it here so students can log in and the scheduled class's absence is on record.</p>
          </div>
        ) : rows.length === 0 ? (
          <div className="mk-state">
            <Search size={24} />
            <h3>No matching reassignments</h3>
            <button type="button" className="mk-btn" onClick={() => { setSearch(""); setKindFilter("all"); }}>Clear filters</button>
          </div>
        ) : (
          <div className="mk-table-scroll">
            <table className="mk-table">
              <caption className="sr-only">Lab reassignments</caption>
              <thead>
                <tr>
                  <th scope="col">Date</th>
                  <th scope="col">Time</th>
                  <th scope="col">Lab</th>
                  <th scope="col">Used by</th>
                  <th scope="col">Released class</th>
                  <th scope="col">Reason</th>
                  <th scope="col">Session</th>
                  <th scope="col"><span className="sr-only">Actions</span></th>
                </tr>
              </thead>
              <tbody>
                {rows.map((r) => {
                  const Icon = KIND_ICON[r.kind];
                  return (
                    <tr key={r.reassignmentId}>
                      <td><span className="mk-date">{dateLabel(r.date)}</span></td>
                      <td>
                        <span className="mk-time">{timeLabel(r.startTime)} – {timeLabel(r.endTime)}</span>
                        <small>{durationText(r.startTime, r.endTime) ?? `${r.hours}h`}</small>
                      </td>
                      <td><span className="mk-lab">{r.roomCode}</span></td>
                      <td>
                        <span className={`lr-kind-badge is-${r.kind}`}><Icon size={11} /> {KIND_LABEL[r.kind]}</span>
                        {r.sectionCode
                          ? <span className="mk-class"><b>{r.sectionCode}</b> {r.subjectCode}</span>
                          : null}
                        <small>{r.faculty ?? "No faculty assigned"}</small>
                        {r.kind === "MakeUp" && !r.hasAttachment && (
                          <Link to="/make-up-classes" className="lr-pending"><FileWarning size={11} /> Approved request not attached</Link>
                        )}
                      </td>
                      <td>
                        {r.releasedSectionCode ? (
                          <>
                            <span className="mk-class"><b>{r.releasedSectionCode}</b> {r.releasedSubjectCode}</span>
                            <small>{r.releasedFaculty ?? "No faculty"} · No Teacher Around</small>
                          </>
                        ) : <span className="mk-muted">Lab was free</span>}
                      </td>
                      <td className="mk-reason">{r.reason ? <span title={r.reason}>{r.reason}</span> : <span className="mk-muted">—</span>}<small>by {r.createdBy}</small></td>
                      <td>{r.kind === "VacantUse" ? <span className="mk-muted">No session</span> : <SessionBadge session={r.session} />}</td>
                      <td className="mk-actions">
                        {!r.session && (
                          <button type="button" className="mk-icon-btn is-danger" title="Remove" aria-label={`Remove reassignment in ${r.roomCode} on ${dateLabel(r.date)}`} disabled={busy} onClick={() => remove(r)}>
                            <Trash2 size={15} />
                          </button>
                        )}
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        )}
        {listState === "ready" && list.length > 0 && (
          <footer className="mk-card-foot">
            Showing {rows.length} of {list.length}. Room changes credit the class's regular hours; make-ups credit their own hours after final confirmation; vacant use credits none.
          </footer>
        )}
      </section>

      {showForm && (
        <ReassignForm
          labs={labs}
          sections={sections}
          sectionsFailed={sectionsFailed}
          faculty={faculty}
          busy={busy}
          error={formError}
          onSave={save}
          onCancel={() => { if (!busyRef.current) { setShowForm(false); setFormError(null); } }}
        />
      )}
    </div>
  );
}
