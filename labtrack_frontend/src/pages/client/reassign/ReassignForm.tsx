import { useEffect, useMemo, useState } from "react";
import {
  AlertTriangle, ArrowRightLeft, BookOpen, CalendarClock, Check, CircleAlert, Clock, DoorOpen, FlaskConical,
  Loader2, Search, UserRound, X,
} from "lucide-react";
import type { CourseSectionSummary } from "@/api/courseSections";
import type { LaboratorySummary } from "@/api/laboratories";
import {
  ReassignmentKind, getLabToday, type FacultyOption, type LabToday, type NewLabReassignment, type ReassignmentKindName,
  type TodaySlot,
} from "@/api/labReassignments";
import { ApiError } from "@/api/client";
import { Drawer } from "../makeup/Drawer";
import { durationText, timeLabel, toHHmm, toMinutes, weekdayName } from "../makeup/timeSlots";

const KINDS: { kind: ReassignmentKindName; title: string; help: string; icon: typeof ArrowRightLeft }[] = [
  {
    kind: "RoomChange",
    title: "Room change",
    help: "The class has its regular meeting today and holds it here instead. Its usual hours are credited, nothing extra.",
    icon: ArrowRightLeft,
  },
  {
    kind: "MakeUp",
    title: "Make-up class",
    help: "Replaces a meeting the class missed. Its hours are credited once confirmed. Attach the approved request later on Make-up Classes.",
    icon: CalendarClock,
  },
  {
    kind: "VacantUse",
    title: "Vacant use",
    help: "No class session: practice, consultation and so on. Logged for lab usage only. No hours, no student logins.",
    icon: DoorOpen,
  },
];

const STATE_CLASS: Record<string, string> = {
  "No show": "is-progress",
  Confirmed: "is-ok",
  "In use": "is-ok",
  Released: "",
  Moved: "",
  Booked: "",
  Scheduled: "",
  Ended: "",
};

const overlaps = (aStart: string, aEnd: string, bStart: string, bEnd: string) => {
  const [as, ae, bs, be] = [toMinutes(aStart), toMinutes(aEnd), toMinutes(bStart), toMinutes(bEnd)];
  return as !== null && ae !== null && bs !== null && be !== null && as < be && bs < ae;
};

export function ReassignForm({
  labs,
  sections,
  sectionsFailed,
  faculty,
  busy,
  error,
  onSave,
  onCancel,
}: {
  labs: LaboratorySummary[];
  sections: CourseSectionSummary[];
  sectionsFailed: boolean;
  faculty: FacultyOption[];
  busy: boolean;
  error: string | null;
  onSave: (p: NewLabReassignment) => void;
  onCancel: () => void;
}) {
  const [labId, setLabId] = useState<number | "">("");
  const [board, setBoard] = useState<LabToday | null>(null);
  const [boardState, setBoardState] = useState<"idle" | "loading" | "ready" | "error">("idle");
  const [boardError, setBoardError] = useState<string | null>(null);
  const [kind, setKind] = useState<ReassignmentKindName | "">("");
  const [sectionId, setSectionId] = useState<number | "">("");
  const [query, setQuery] = useState("");
  const [facultyId, setFacultyId] = useState("");
  const [start, setStart] = useState("");
  const [end, setEnd] = useState("");
  const [reason, setReason] = useState("");
  const [releaseId, setReleaseId] = useState<number | null>(null);

  const lab = labs.find((l) => l.labId === labId) ?? null;
  const section = sections.find((s) => s.sectionId === sectionId) ?? null;
  const today = board?.date.slice(0, 10) ?? "";
  const todayName = today ? weekdayName(today) : "";

  const loadBoard = (id: number) => {
    setBoardState("loading");
    setBoardError(null);
    getLabToday(id)
      .then((b) => { setBoard(b); setBoardState("ready"); })
      .catch((e) => { setBoard(null); setBoardState("error"); setBoardError(e instanceof ApiError ? e.message : "Could not load today's schedule."); });
  };

  useEffect(() => {
    setReleaseId(null);
    if (labId === "") { setBoard(null); setBoardState("idle"); return; }
    loadBoard(labId);
  }, [labId]);

  // Classes that fit the chosen use: a room change needs a meeting today in another lab.
  const q = query.trim().toLowerCase();
  const candidates = useMemo(() => {
    const list = kind === "RoomChange"
      ? sections.filter((s) => s.meetings.some((m) => m.dayOfWeek === todayName) && !s.meetings.some((m) => m.dayOfWeek === todayName && m.laboratory.labId === labId))
      : kind === "MakeUp"
        ? sections.filter((s) => !s.meetings.some((m) => m.dayOfWeek === todayName))
        : [];
    return list
      .filter((s) => !q || s.sectionCode.toLowerCase().includes(q) || s.subject.code.toLowerCase().includes(q)
        || s.subject.title.toLowerCase().includes(q) || (s.faculty ?? "").toLowerCase().includes(q))
      .sort((a, b) => a.sectionCode.localeCompare(b.sectionCode, undefined, { numeric: true }));
  }, [sections, kind, todayName, labId, q]);

  const nowHHmm = board ? toHHmm(board.now) : "";

  // Releasing a no-show slot fills in the time: from now until that slot ends.
  const pickRelease = (s: TodaySlot) => {
    if (!s.sectionId) return;
    setReleaseId(s.sectionId);
    setStart(nowHHmm && nowHHmm > toHHmm(s.startTime) ? nowHHmm : toHHmm(s.startTime));
    setEnd(toHHmm(s.endTime));
  };

  const pickSection = (s: CourseSectionSummary) => {
    setSectionId(s.sectionId);
    setQuery("");
    if (kind === "RoomChange" && !start && !end) {
      const m = s.meetings.find((x) => x.dayOfWeek === todayName);
      if (m) { setStart(toHHmm(m.startTime)); setEnd(toHHmm(m.endTime)); }
    }
  };

  const chooseKind = (k: ReassignmentKindName) => {
    setKind(k);
    setSectionId("");
    setFacultyId("");
    setQuery("");
  };

  // What the chosen time runs into, from today's board. The server checks again on save.
  const timeOk = start !== "" && end !== "" && (toMinutes(end) ?? 0) > (toMinutes(start) ?? 0);
  const timeProblem = start && end && !timeOk ? "The end time must be later than the start time."
    : timeOk && nowHHmm && end <= nowHHmm ? "That time is already over. A reassignment covers time still ahead today." : null;
  // Only the time still ahead counts, as on the server.
  const from = nowHHmm && nowHHmm > start ? nowHHmm : start;
  const hits = board && timeOk && !timeProblem ? board.slots.filter((s) => s.state !== "Released" && s.state !== "Moved" && overlaps(from, end, s.startTime, s.endTime)) : [];
  const regularHits = hits.filter((s) => s.source === "Regular" && s.state !== "Ended");
  const booked = hits.filter((s) => s.source !== "Regular");
  const blocking = [
    ...booked.map((s) => `${s.source}: ${s.sectionCode ?? s.faculty ?? "another faculty member"}, ${timeLabel(s.startTime)} – ${timeLabel(s.endTime)}`),
    ...regularHits.filter((s) => !s.canRelease).map((s) => `${s.sectionCode} (${timeLabel(s.startTime)} – ${timeLabel(s.endTime)}): ${s.message}`),
    ...(regularHits.length > 1 ? ["The time covers more than one scheduled class. Shorten it."] : []),
  ];
  const toRelease = regularHits.length === 1 && regularHits[0].canRelease ? regularHits[0] : null;
  const releaseConfirmed = !toRelease || releaseId === toRelease.sectionId;

  const who = kind === "VacantUse" ? facultyId !== "" : sectionId !== "";
  const missing = [
    labId === "" && "laboratory",
    kind === "" && "type of use",
    kind !== "" && !who && (kind === "VacantUse" ? "faculty member" : "class"),
    (!start || !end) && "time",
    !releaseConfirmed && "confirm releasing the slot",
  ].filter(Boolean) as string[];
  const ready = missing.length === 0 && !timeProblem && blocking.length === 0 && boardState === "ready";

  const submit = () => {
    if (!ready || busy || labId === "" || kind === "") return;
    onSave({
      labId,
      kind: ReassignmentKind[kind],
      sectionId: kind === "VacantUse" || sectionId === "" ? undefined : sectionId,
      facultyId: kind === "VacantUse" ? facultyId : undefined,
      startTime: `${start}:00`,
      endTime: `${end}:00`,
      reason: reason.trim() || undefined,
      releaseSectionId: toRelease?.sectionId ?? undefined,
    });
  };

  const footer = (
    <div className="mk-form-foot">
      {error && <p className="mk-alert is-error" role="alert"><CircleAlert size={14} /> {error}</p>}
      <div className="mk-form-actions">
        <span className="mk-missing" aria-live="polite">
          {busy ? "Saving to the server…" : missing.length ? `Still needed: ${missing.join(", ")}` : timeProblem || blocking.length ? "Fix the highlighted problems." : "Ready to save."}
        </span>
        <button type="button" className="mk-btn" onClick={onCancel} disabled={busy}>Cancel</button>
        <button type="button" className="mk-btn is-primary" onClick={submit} disabled={!ready || busy}>
          {busy ? <Loader2 size={14} className="mk-spin" /> : <Check size={14} />}
          {busy ? "Saving…" : "Save reassignment"}
        </button>
      </div>
    </div>
  );

  return (
    <Drawer title="Lend a laboratory" eyebrow="Lab reassignment · today" onClose={onCancel} locked={busy} footer={footer} wide
      subtitle="Record a faculty member using a lab they weren't scheduled in, allowed because nobody is using it. For today only.">
      {/* 1. Lab and today's schedule */}
      <section className="mk-step">
        <h3><span>1</span> Laboratory</h3>
        <div className="mk-labs" role="radiogroup" aria-label="Laboratory">
          {labs.map((l) => (
            <button key={l.labId} type="button" role="radio" aria-checked={labId === l.labId} className={labId === l.labId ? "is-on" : ""} onClick={() => setLabId(l.labId)} title={l.name} data-autofocus={labs[0] === l ? true : undefined}>
              {l.roomCode}
            </button>
          ))}
          {labs.length === 0 && <span className="mk-muted">Loading labs…</span>}
        </div>

        {boardState === "loading" && <p className="mk-hint"><Loader2 size={12} className="mk-spin" /> Loading today's schedule…</p>}
        {boardState === "error" && (
          <p className="mk-alert is-error"><CircleAlert size={14} /> {boardError} <button type="button" className="mk-link" onClick={() => labId !== "" && loadBoard(labId)}>Retry</button></p>
        )}
        {board && boardState === "ready" && (
          <div className="lr-board">
            <p className="lr-board-head">
              <b>{lab?.roomCode}</b> today, {todayName} · now {timeLabel(board.now)}
              <button type="button" className="mk-link" onClick={() => loadBoard(board.laboratory.labId)} disabled={busy}>Refresh</button>
            </p>
            {board.slots.length === 0 ? (
              <p className="mk-muted">Nothing is scheduled here today. The lab is free all day.</p>
            ) : (
              <ul>
                {board.slots.map((s, i) => (
                  <li key={`${s.source}-${s.sectionId ?? i}-${s.startTime}`} className={releaseId !== null && releaseId === s.sectionId && s.source === "Regular" ? "is-picked" : ""}>
                    <span className="lr-time">{timeLabel(s.startTime)} – {timeLabel(s.endTime)}</span>
                    <span className="lr-who">
                      <b>{s.sectionCode ?? s.faculty ?? "—"}</b> {s.subjectCode}
                      <small>{s.source}{s.faculty && s.sectionCode ? ` · ${s.faculty}` : ""}</small>
                    </span>
                    <span className={`mk-badge ${STATE_CLASS[s.state] ?? ""}`} title={s.message}>{s.state}</span>
                    {s.canRelease && (
                      releaseId === s.sectionId
                        ? <button type="button" className="mk-link is-quiet" onClick={() => setReleaseId(null)} disabled={busy}><X size={12} /> Keep slot</button>
                        : <button type="button" className="mk-btn" onClick={() => pickRelease(s)} disabled={busy}>Release slot</button>
                    )}
                    {!s.canRelease && s.source === "Regular" && s.state === "Scheduled" && <small className="lr-msg">{s.message}</small>}
                  </li>
                ))}
              </ul>
            )}
            <p className="mk-field-help">
              A scheduled class can be released {board.graceMinutes} minutes after it starts if its faculty hasn't confirmed and no student has logged in.
              Releasing marks it "No Teacher Around" and it can't be confirmed today.
            </p>
          </div>
        )}
      </section>

      {/* 2. Type of use */}
      <section className="mk-step">
        <h3><span>2</span> How is the lab being used?</h3>
        <div className="lr-kinds" role="radiogroup" aria-label="Type of use">
          {KINDS.map((k) => (
            <button key={k.kind} type="button" role="radio" aria-checked={kind === k.kind} className={`lr-kind ${kind === k.kind ? "is-on" : ""}`} onClick={() => chooseKind(k.kind)} disabled={busy}>
              <k.icon size={16} />
              <span><b>{k.title}</b><small>{k.help}</small></span>
            </button>
          ))}
        </div>
      </section>

      {/* 3. Who */}
      {kind !== "" && (
        <section className="mk-step">
          <h3><span>3</span> {kind === "VacantUse" ? "Faculty member" : "Class"}</h3>
          {kind === "VacantUse" ? (
            <label className="mk-field">
              <span className="mk-label"><UserRound size={13} /> Faculty member using the lab</span>
              <select value={facultyId} onChange={(e) => setFacultyId(e.target.value)} disabled={busy}>
                <option value="">Choose…</option>
                {faculty.map((f) => <option key={f.id} value={f.id}>{f.fullName} ({f.schoolId})</option>)}
              </select>
            </label>
          ) : section ? (
            <div className="mk-picked">
              <BookOpen size={16} />
              <div>
                <strong>{section.subject.code} — {section.subject.title}</strong>
                <small>Section {section.sectionCode}{section.faculty ? ` · ${section.faculty}` : " · No faculty assigned"}</small>
              </div>
              <button type="button" className="mk-link" onClick={() => setSectionId("")} disabled={busy}>Change</button>
            </div>
          ) : sectionsFailed ? (
            <p className="mk-alert is-error"><CircleAlert size={14} /> The class list could not be loaded. Close this form and try again.</p>
          ) : !today ? (
            <p className="mk-muted">Choose the laboratory first.</p>
          ) : (
            <div className="mk-section-picker">
              <p className="mk-hint">
                {kind === "RoomChange"
                  ? `Classes with a lab meeting today (${todayName}) in another laboratory.`
                  : `Classes without a lab meeting on ${todayName}s. A class that meets today is a room change instead.`}
              </p>
              <label className="mk-search">
                <Search size={15} />
                <input value={query} onChange={(e) => setQuery(e.target.value)} placeholder="Search class code, subject or faculty" aria-label="Search classes" />
                {query && <button type="button" aria-label="Clear" onClick={() => setQuery("")}><X size={13} /></button>}
              </label>
              <div className="mk-section-list" role="listbox" aria-label="Classes">
                {candidates.map((s) => (
                  <button key={s.sectionId} type="button" role="option" aria-selected={false} onClick={() => pickSection(s)}>
                    <b>{s.sectionCode}</b>
                    <span>{s.subject.code} {s.subject.title}</span>
                    <small>{s.faculty ?? "No faculty"}</small>
                  </button>
                ))}
                {candidates.length === 0 && <p className="mk-muted">{sections.length ? "No class fits." : "Loading classes…"}</p>}
              </div>
            </div>
          )}
        </section>
      )}

      {/* 4. Time and reason */}
      <section className="mk-step">
        <h3><span>{kind === "" ? 3 : 4}</span> Time and reason</h3>
        <div className="mk-custom">
          <label className="mk-field">
            <span className="mk-label"><Clock size={13} /> Start time</span>
            <input type="time" value={start} onChange={(e) => setStart(e.target.value)} className={timeProblem ? "is-invalid" : ""} disabled={busy} />
          </label>
          <label className="mk-field">
            <span className="mk-label"><Clock size={13} /> End time</span>
            <input type="time" value={end} onChange={(e) => setEnd(e.target.value)} className={timeProblem ? "is-invalid" : ""} disabled={busy} />
          </label>
          {timeProblem && <span className="mk-field-error mk-span-2">{timeProblem}</span>}
          {timeOk && !timeProblem && <span className="mk-field-help mk-span-2">{timeLabel(start)} – {timeLabel(end)} · {durationText(start, end)}</span>}
        </div>

        {toRelease && (
          <label className={`lr-release ${releaseConfirmed ? "is-on" : ""}`}>
            <input type="checkbox" checked={releaseConfirmed} onChange={(e) => setReleaseId(e.target.checked ? toRelease.sectionId : null)} disabled={busy} />
            <span>
              Release class <b>{toRelease.sectionCode}</b>{toRelease.faculty ? ` (${toRelease.faculty})` : ""}, {timeLabel(toRelease.startTime)} – {timeLabel(toRelease.endTime)}.
              <small>It is marked "No Teacher Around", the PC Agent stops offering it, and it can't be confirmed today. Its faculty will need a make-up class.</small>
            </span>
          </label>
        )}

        {blocking.length > 0 && (
          <div className="mk-alert is-warn" role="status">
            <AlertTriangle size={14} />
            <div>
              <b>{lab?.roomCode} isn't free for that time</b>
              <ul>{blocking.map((b, i) => <li key={i}>{b}</li>)}</ul>
            </div>
          </div>
        )}

        <label className="mk-field">
          <span className="mk-label">Reason <em>optional</em></span>
          <input value={reason} maxLength={300} onChange={(e) => setReason(e.target.value)} placeholder="e.g. Own lab's projector broken; CL2 faculty absent" disabled={busy} />
          <span className="mk-field-help mk-right">{reason.length}/300</span>
        </label>
      </section>

      <section className="mk-step mk-review">
        <h3><span>✓</span> Review</h3>
        <dl>
          <div><dt><FlaskConical size={12} /> Laboratory</dt><dd>{lab ? `${lab.roomCode} · ${lab.name}` : "—"}</dd></div>
          <div><dt>Use</dt><dd>{KINDS.find((k) => k.kind === kind)?.title ?? "—"}</dd></div>
          <div><dt>By</dt><dd>{kind === "VacantUse" ? faculty.find((f) => f.id === facultyId)?.fullName ?? "—" : section ? `${section.sectionCode} · ${section.faculty ?? "No faculty"}` : "—"}</dd></div>
          <div><dt>Time</dt><dd>{timeOk ? `${timeLabel(start)} – ${timeLabel(end)}` : "—"}</dd></div>
          <div><dt>Releases</dt><dd>{toRelease ? `${toRelease.sectionCode} (${toRelease.faculty ?? "no faculty"})` : "Nothing; the lab is free then"}</dd></div>
        </dl>
        <p className="mk-note">
          {kind === "VacantUse" ? "Vacant use credits no hours and students can't log in for it."
            : kind === "MakeUp" ? "A make-up class is created for today. Students log in on the PC Agent, the faculty confirms with their PIN, and hours count after final confirmation."
              : "Students log in on the PC Agent in this lab, and the faculty confirms the regular meeting as usual."}
        </p>
      </section>
    </Drawer>
  );
}
