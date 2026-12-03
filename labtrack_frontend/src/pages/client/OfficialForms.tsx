import { useEffect, useMemo, useRef, useState } from "react";
import { useQuery } from "@tanstack/react-query";
import { AlertTriangle, CalendarDays, ClipboardList, FileSpreadsheet, FileText, Loader2, UserRound } from "lucide-react";
import { useRole } from "@/contexts/RoleContext";
import { useAuth } from "@/contexts/AuthContext";
import { getAcademicYears, semesterName } from "@/api/academicYears";
import { getCourseSections } from "@/api/courseSections";
import { getAttendanceLogsheet, getFacultyUtilization } from "@/api/reports";
import { ApiError } from "@/api/client";
import { SearchableSelect } from "@/components/ui/searchable-select";
import { FormTemplateSettings } from "@/components/official-forms/FormTemplateSettings";
import { addDays, dateCovered, fromIso, hours, mondayOf, toIso, withLabSuffix } from "@/components/weekly-report/report-format";
import { termWeeks } from "@/utils/termWeeks";
import { REPORT_HEADER } from "@/utils/reportHeader";
import { downloadAttendanceLogsheet, downloadFacultyUtilization, logsheetRange } from "@/utils/officialForms/forms";
import { clockTime, shortDate } from "@/utils/officialForms/pagedWorkbook";
import { snackbar } from "@/utils/snackbar";
import "./weekly-report.css";
import "./official-forms.css";

type Tab = "utilization" | "logsheet";
const ALL = "__all__";
const manilaToday = () => new Date(Date.now() + 8 * 60 * 60 * 1000).toISOString().slice(0, 10);
const validDate = (v: string) => /^\d{4}-\d{2}-\d{2}$/.test(v) && Number.isFinite(fromIso(v).getTime());
const remember = (key: string) => { try { return localStorage.getItem(`labtrack.officialForms.${key}`) ?? ""; } catch { return ""; } };
const keep = (key: string, value: string) => { try { localStorage.setItem(`labtrack.officialForms.${key}`, value); } catch { /* optional */ } };

export function OfficialFormsPage() {
  const { role } = useRole();
  const { user } = useAuth();
  const allowed = role === "Custodian" || role === "Administrator" || role === "LabAssistant";
  const canEditTemplates = role === "Custodian" || role === "Administrator";
  const [tab, setTab] = useState<Tab>("utilization");
  const [selectedPeriod, setSelectedPeriod] = useState<number | null>(null);
  const [templateBusy, setTemplateBusy] = useState(false);

  const yearsQuery = useQuery({ queryKey: ["official-forms", "years"], queryFn: getAcademicYears, enabled: allowed, staleTime: 60_000, retry: false });
  const years = yearsQuery.data ?? [];
  const ayId = selectedPeriod ?? (years.find(y => y.isActive) ?? years[0])?.ayId;
  const ay = years.find(y => y.ayId === ayId);
  const sectionsQuery = useQuery({ queryKey: ["official-forms", "sections", ayId], queryFn: () => getCourseSections({ ayId }), enabled: allowed && !!ayId, staleTime: 60_000, retry: false });
  const sections = sectionsQuery.data ?? [];

  if (!allowed) return <div className="wr-restricted"><FileText size={28} /><h1>Official Forms is restricted</h1><p>This page is available to laboratory staff only.</p></div>;

  const periodField = <div className="wr-config-field">
    <label htmlFor="of-period">Academic term</label>
    <SearchableSelect id="of-period" ariaLabel="Academic term" value={ayId ? String(ayId) : ""} onValueChange={v => setSelectedPeriod(Number(v))}
      disabled={templateBusy || yearsQuery.isPending || yearsQuery.isError} placeholder={yearsQuery.isPending ? "Loading academic terms…" : "Choose academic term"}
      options={years.map(y => ({ value: String(y.ayId), label: semesterName(y), description: y.isActive ? "Active academic period" : "Historical academic period" }))} />
  </div>;

  return <div className="wr-page of-page">
    <div className="wr-controls no-print">
      <header className="wr-heading">
        <div>
          <p className="wr-eyebrow">LABORATORY MANAGEMENT / ACADEMIC AFFAIRS FORMS</p>
          <h1>Official Forms</h1>
          <p>Fill the Academic Affairs Office forms from confirmed sessions and PC Agent logins, ready to print and sign.</p>
        </div>
        <span className="wr-document-type"><FileText size={16} />Excel, from the office template</span>
      </header>

      <div className="of-tabs" role="tablist" aria-label="Form">
        <button type="button" role="tab" aria-selected={tab === "utilization"} className={tab === "utilization" ? "is-active" : ""} onClick={() => setTab("utilization")} disabled={templateBusy}>
          <UserRound size={15} /><span>Faculty Utilization Report<small>F-13050-206 · weekly, per faculty</small></span></button>
        <button type="button" role="tab" aria-selected={tab === "logsheet"} className={tab === "logsheet" ? "is-active" : ""} onClick={() => setTab("logsheet")} disabled={templateBusy}>
          <ClipboardList size={15} /><span>Attendance Logsheet<small>F-13050-249 · per class, with login times</small></span></button>
      </div>

      {yearsQuery.isError && <div className="wr-notice is-error" role="alert"><AlertTriangle size={15} /><span>Academic terms could not be loaded.</span>
        <button onClick={() => void yearsQuery.refetch()}>Try again</button></div>}

      {tab === "utilization"
        ? <UtilizationTab key="u" ay={ay} ayId={ayId} periodField={periodField} sections={sections} preparedBy={user?.fullName ?? ""} canEdit={canEditTemplates} templateBusy={templateBusy} setTemplateBusy={setTemplateBusy} />
        : <LogsheetTab key="l" ay={ay} ayId={ayId} periodField={periodField} sections={sections} sectionsLoading={sectionsQuery.isPending} canEdit={canEditTemplates} templateBusy={templateBusy} setTemplateBusy={setTemplateBusy} />}
    </div>
  </div>;
}

type Sections = Awaited<ReturnType<typeof getCourseSections>>;
type Year = Awaited<ReturnType<typeof getAcademicYears>>[number];
interface TabProps { ay?: Year; ayId?: number; periodField: React.ReactNode; sections: Sections; canEdit: boolean; templateBusy: boolean; setTemplateBusy: (b: boolean) => void }

// ------------------------------------------------------------------ F-13050-206

function UtilizationTab({ ay, ayId, periodField, sections, preparedBy, canEdit, templateBusy, setTemplateBusy }: TabProps & { preparedBy: string }) {
  const [weekStart, setWeekStart] = useState("");
  const [facultyId, setFacultyId] = useState(ALL);
  const [reportDate, setReportDate] = useState(manilaToday);
  const [departmentHead, setDepartmentHead] = useState(() => remember("departmentHead"));
  const [department, setDepartment] = useState(() => remember("department") || REPORT_HEADER.department);
  const [exporting, setExporting] = useState(false); const lock = useRef(false);

  const weeks = useMemo(() => ay ? termWeeks(ay, 5) : [], [ay]);
  const currentMonday = toIso(mondayOf(fromIso(manilaToday())));
  useEffect(() => {
    if (!weeks.length) { setWeekStart(""); return; }
    setWeekStart(w => weeks.some(x => x.iso === w) ? w : weeks.some(x => x.iso === currentMonday) ? currentMonday : currentMonday < weeks[0].iso ? weeks[0].iso : weeks[weeks.length - 1].iso);
  }, [weeks, currentMonday]);
  const week = weeks.find(w => w.iso === weekStart);

  const faculty = useMemo(() => {
    const map = new Map<string, string>();
    for (const s of sections) if (s.facultyId && s.faculty) map.set(s.facultyId, s.faculty);
    return [...map].map(([id, name]) => ({ id, name })).sort((a, b) => a.name.localeCompare(b.name));
  }, [sections]);
  useEffect(() => { if (facultyId !== ALL && sections.length && !faculty.some(f => f.id === facultyId)) setFacultyId(ALL); }, [faculty, facultyId, sections.length]);

  const enabled = !!ayId && !!week;
  const query = useQuery({
    queryKey: ["official-forms", "utilization", ayId, weekStart, facultyId],
    queryFn: () => getFacultyUtilization(ayId!, weekStart, facultyId === ALL ? undefined : facultyId),
    enabled, staleTime: 0, retry: false,
  });
  const report = enabled ? query.data : undefined;
  const locked = exporting || templateBusy;
  const dateOk = validDate(reportDate);
  const formCount = report?.faculty.reduce((n, f) => n + f.classes.length, 0) ?? 0;

  async function download() {
    if (!report || !dateOk || lock.current || templateBusy) return;
    lock.current = true; setExporting(true);
    try {
      const name = await downloadFacultyUtilization({ report, reportDate, departmentHead, department, preparedBy });
      snackbar.success(`Excel file prepared: ${name}`);
    } catch (e) { snackbar.error(e instanceof Error ? e.message : "Could not make the Excel file."); }
    finally { lock.current = false; setExporting(false); }
  }

  return <>
    <section className="wr-configuration of-configuration" aria-label="Utilization report settings">
      {periodField}
      <div className="wr-config-field">
        <label htmlFor="of-week">Week</label>
        <SearchableSelect id="of-week" ariaLabel="Week" value={weekStart} onValueChange={setWeekStart} disabled={locked || !weeks.length} placeholder="Choose week"
          searchPlaceholder="Search weeks and dates…" options={weeks.map(w => ({ value: w.iso, label: `${w.term} · Week ${w.number}`, description: w.label }))} />
      </div>
      <div className="wr-config-field">
        <label htmlFor="of-faculty">Faculty</label>
        <SearchableSelect id="of-faculty" ariaLabel="Faculty" value={facultyId} onValueChange={setFacultyId} disabled={locked} placeholder="Choose faculty"
          searchPlaceholder="Search faculty…" options={[{ value: ALL, label: "All faculty", description: "One sheet per faculty member" }, ...faculty.map(f => ({ value: f.id, label: f.name }))]} />
      </div>
      <div className="wr-config-field">
        <label htmlFor="of-date">Report date</label>
        <input id="of-date" type="date" value={reportDate} onChange={e => setReportDate(e.target.value)} disabled={locked} />
      </div>
      <div className="wr-config-field">
        <label htmlFor="of-head">To (Department Head)</label>
        <input id="of-head" value={departmentHead} placeholder="Name of the Department Head" disabled={locked}
          onChange={e => { setDepartmentHead(e.target.value); keep("departmentHead", e.target.value); }} />
      </div>
      <div className="wr-config-field">
        <label htmlFor="of-dept">Department</label>
        <input id="of-dept" value={department} placeholder="e.g. CCE" disabled={locked}
          onChange={e => { setDepartment(e.target.value); keep("department", e.target.value); }} />
      </div>
    </section>

    <div className="wr-action-bar">
      <div className="wr-document-context"><CalendarDays size={15} />
        <span>{week ? `${week.term} · Week ${week.number} · ${dateCovered(weekStart, toIso(addDays(fromIso(weekStart), 5)))}${report ? ` · ${formCount} form${formCount === 1 ? "" : "s"}` : ""}` : "Select an academic term and week"}</span>
        <button type="button" className="wr-current-week" onClick={() => setWeekStart(currentMonday)} disabled={locked || !weeks.some(w => w.iso === currentMonday) || weekStart === currentMonday}>This week</button>
      </div>
      <div className="wr-report-actions">
        <button type="button" className="wr-primary" onClick={() => void download()} disabled={!report || !formCount || !dateOk || locked || query.isFetching}>
          {exporting ? <Loader2 size={15} className="wr-spin" /> : <FileSpreadsheet size={15} />}{exporting ? "Making the file…" : "Download Excel"}</button>
      </div>
    </div>
    <div className="wr-hours-context">
      <strong>One form per class and laboratory; with "All faculty", one sheet per faculty member.</strong>
      <p>Dates and hours are the finally confirmed sessions of the week (Monday to Saturday). Previous is the hours credited before this week in that laboratory; Total is Previous + Current. Signature lines stay blank for signing.</p>
    </div>
    {enabled && query.isError && <div className="wr-notice is-error" role="alert"><AlertTriangle size={15} />
      <span>{query.error instanceof ApiError ? query.error.message : "Could not load the report."}</span><button onClick={() => void query.refetch()}>Retry</button></div>}

    <FormTemplateSettings kind="faculty-utilization" canEdit={canEdit} disabled={exporting} onBusyChange={setTemplateBusy} />

    <section className="of-preview" aria-label="Forms to be generated">
      {!enabled || query.isPending ? <PreviewState loading={enabled && query.isPending} text={enabled ? "Loading confirmed sessions…" : "Choose an academic term and week."} />
        : !report || report.faculty.length === 0 ? <PreviewState text="No faculty member has a laboratory class in this week." />
        : <table className="of-table">
          <thead><tr><th>Faculty</th><th>Laboratory</th><th>Code</th><th>Course</th><th>Time</th><th>Regular lab</th><th>Make-up</th><th className="num">Current</th><th className="num">Previous</th><th className="num">Total</th></tr></thead>
          <tbody>{report.faculty.flatMap(f => f.classes.map((c, i) => <tr key={`${f.facultyId}-${c.sectionId}-${c.laboratory.labId}`} className={i === 0 ? "of-group-start" : ""}>
            <td>{i === 0 ? <strong>{f.faculty}</strong> : null}</td>
            <td>{c.laboratory.roomCode || c.laboratory.name}</td>
            <td>{c.sectionCode}</td>
            <td title={c.subjectTitle}>{withLabSuffix(c.subjectCode)}</td>
            <td>{c.time}</td>
            <td>{c.regular.length ? c.regular.map(r => `${shortDate(r.date)} (${hours(r.hours)}h)`).join(", ") : <span className="of-muted">none</span>}</td>
            <td>{c.makeUp.length ? c.makeUp.map(r => `${shortDate(r.date)} (${hours(r.hours)}h)`).join(", ") : <span className="of-muted">none</span>}</td>
            <td className="num">{hours(c.currentHours)}</td>
            <td className="num">{hours(c.previousHours)}</td>
            <td className="num"><strong>{hours(c.totalHours)}</strong></td>
          </tr>))}</tbody>
        </table>}
    </section>
  </>;
}

// ------------------------------------------------------------------ F-13050-249

function LogsheetTab({ ayId, periodField, sections, sectionsLoading, canEdit, templateBusy, setTemplateBusy }: TabProps & { sectionsLoading: boolean }) {
  const today = manilaToday();
  const thisMonday = toIso(mondayOf(fromIso(today)));
  const [sectionId, setSectionId] = useState("");
  const [from, setFrom] = useState(thisMonday);
  const [to, setTo] = useState(toIso(addDays(fromIso(thisMonday), 5)));
  const [exporting, setExporting] = useState(false); const lock = useRef(false);
  useEffect(() => { setSectionId(""); }, [ayId]);

  const options = useMemo(() => [...sections]
    .sort((a, b) => a.sectionCode.localeCompare(b.sectionCode, undefined, { numeric: true }))
    .map(s => ({ value: String(s.sectionId), label: `${s.sectionCode} · ${withLabSuffix(s.subject.code)}`, description: `${s.subject.title}${s.faculty ? ` · ${s.faculty}` : ""}` })), [sections]);

  const rangeOk = validDate(from) && validDate(to) && from <= to;
  const enabled = !!sectionId && rangeOk;
  const query = useQuery({
    queryKey: ["official-forms", "logsheet", sectionId, from, to],
    queryFn: () => getAttendanceLogsheet(Number(sectionId), from, to),
    enabled, staleTime: 0, retry: false,
  });
  const sheet = enabled ? query.data : undefined;
  const locked = exporting || templateBusy;

  function setWeek(monday: string) { setFrom(monday); setTo(toIso(addDays(fromIso(monday), 5))); }
  async function download() {
    if (!sheet || lock.current || templateBusy) return;
    lock.current = true; setExporting(true);
    try { snackbar.success(`Excel file prepared: ${await downloadAttendanceLogsheet(sheet)}`); }
    catch (e) { snackbar.error(e instanceof Error ? e.message : "Could not make the Excel file."); }
    finally { lock.current = false; setExporting(false); }
  }

  const present = (d: string) => sheet?.students.filter(s => s.times[d]).length ?? 0;

  return <>
    <section className="wr-configuration of-configuration is-logsheet" aria-label="Logsheet settings">
      {periodField}
      <div className="wr-config-field of-wide">
        <label htmlFor="of-class">Class</label>
        <SearchableSelect id="of-class" ariaLabel="Class" value={sectionId} onValueChange={setSectionId} disabled={locked || sectionsLoading}
          placeholder={sectionsLoading ? "Loading classes…" : "Choose class"} searchPlaceholder="Search code, subject or faculty…" options={options} />
      </div>
      <div className="wr-config-field">
        <label htmlFor="of-from">From</label>
        <input id="of-from" type="date" value={from} onChange={e => setFrom(e.target.value)} disabled={locked} />
      </div>
      <div className="wr-config-field">
        <label htmlFor="of-to">To</label>
        <input id="of-to" type="date" value={to} onChange={e => setTo(e.target.value)} disabled={locked} />
      </div>
    </section>

    <div className="wr-action-bar">
      <div className="wr-document-context"><CalendarDays size={15} />
        <span>{!rangeOk ? "Choose a valid date range" : sheet ? `${logsheetRange(from, to)} · ${sheet.dates.length} lab date${sheet.dates.length === 1 ? "" : "s"} · ${sheet.students.length} student${sheet.students.length === 1 ? "" : "s"}` : logsheetRange(from, to)}</span>
        <button type="button" className="wr-current-week" onClick={() => setWeek(thisMonday)} disabled={locked}>This week</button>
        <button type="button" className="wr-current-week" onClick={() => setWeek(toIso(addDays(fromIso(thisMonday), -7)))} disabled={locked}>Last week</button>
      </div>
      <div className="wr-report-actions">
        <button type="button" className="wr-primary" onClick={() => void download()} disabled={!sheet || locked || query.isFetching}>
          {exporting ? <Loader2 size={15} className="wr-spin" /> : <FileSpreadsheet size={15} />}{exporting ? "Making the file…" : "Download Excel"}</button>
      </div>
    </div>
    <div className="wr-hours-context">
      <strong>Each Time In cell is the student's first PC Agent login that day; blank means no login.</strong>
      <p>Lab dates are the class's regular meetings and make-up classes (marked MU) in the range, plus any other day a student logged in. 25 students and 6 dates per page, as on the printed form; more continue on the next pages.</p>
    </div>
    {!rangeOk && <div className="wr-notice is-warning" role="status"><CalendarDays size={15} /><span>The start date must be on or before the end date.</span></div>}
    {enabled && query.isError && <div className="wr-notice is-error" role="alert"><AlertTriangle size={15} />
      <span>{query.error instanceof ApiError ? query.error.message : "Could not load the logsheet."}</span><button onClick={() => void query.refetch()}>Retry</button></div>}

    <FormTemplateSettings kind="attendance-logsheet" canEdit={canEdit} disabled={exporting} onBusyChange={setTemplateBusy} />

    <section className="of-preview" aria-label="Logsheet preview">
      {!enabled || query.isPending ? <PreviewState loading={enabled && query.isPending} text={!sectionId ? "Choose a class to preview its logsheet." : "Loading logins…"} />
        : !sheet ? <PreviewState text="The logsheet could not be loaded." />
        : <>
          <div className="of-sheet-meta">
            <span><b>Laboratory</b>{sheet.laboratory || "—"}</span>
            <span><b>Subject</b>{withLabSuffix(sheet.subjectCode)} ({sheet.sectionCode}) · {sheet.subjectTitle}</span>
            <span><b>Time</b>{sheet.time || "—"}</span>
            <span><b>Professor</b>{sheet.professor ?? "—"}</span>
          </div>
          {sheet.dates.length === 0 || sheet.students.length === 0
            ? <PreviewState text={sheet.students.length === 0 ? "This class has no students on its class list." : "The class has no lab dates in this range."} />
            : <div className="of-scroll"><table className="of-table is-logsheet">
              <thead><tr><th className="num">#</th><th>Name of Student</th>{sheet.dates.map(d => <th key={d.date} className="of-date">{shortDate(d.date)}{d.makeUp && <small>MU</small>}<small>{present(d.date)}/{sheet.students.length}</small></th>)}</tr></thead>
              <tbody>{sheet.students.map((s, i) => <tr key={s.studentId}>
                <td className="num">{i + 1}.</td>
                <td>{s.name}{!s.enrolled && <span className="of-flag" title="Logged in but not on the class list">not on list</span>}</td>
                {sheet.dates.map(d => <td key={d.date} className="of-time">{s.times[d.date] ? clockTime(s.times[d.date]) : ""}</td>)}
              </tr>)}</tbody>
            </table></div>}
        </>}
    </section>
  </>;
}

function PreviewState({ text, loading }: { text: string; loading?: boolean }) {
  return <div className="wr-preview-state of-state">{loading ? <Loader2 size={26} className="wr-spin" /> : <FileText size={26} />}<p>{text}</p></div>;
}
