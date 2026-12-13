import { Link } from "react-router-dom";
import { useEffect, useMemo, useState } from "react";
import { useQuery } from "@tanstack/react-query";
import {
  ArrowDownWideNarrow, BookOpen, ChevronDown, CircleAlert, Clock, GraduationCap, RefreshCw, Search, ShieldCheck, UserRound, Users, X,
} from "lucide-react";
import { useRole, canAccess } from "@/contexts/RoleContext";
import { Restricted } from "@/components/Restricted";
import { SearchableSelect } from "@/components/ui/searchable-select";
import { getAcademicYears, semesterName } from "@/api/academicYears";
import { getCourseSections, type Compliance, type CourseSectionSummary } from "@/api/courseSections";
import "./faculty-progress.css";

type Status = Compliance["status"];
type Filter = "all" | "attention" | "onTrack";
type Sort = "name" | "progress" | "classes";

interface FacultyGroup {
  key: string;
  name: string;
  assigned: boolean;
  sections: CourseSectionSummary[];
  /** Set while a search shows only some of the faculty's classes: how many they have in all. */
  totalClasses?: number;
  confirmed: number;
  required: number;
  percent: number | null;
  counts: Record<Status | "none", number>;
  worst: Status | "none";
}

const STATUS_LABEL: Record<Status | "none", string> = {
  Compliant: "Compliant", AtRisk: "At risk", NonCompliant: "Non-compliant", none: "No record yet",
};
const STATUS_RANK: Record<Status | "none", number> = { NonCompliant: 3, AtRisk: 2, none: 1, Compliant: 0 };
const filters: { value: Filter; label: string }[] = [
  { value: "all", label: "All faculty" },
  { value: "attention", label: "Needs attention" },
  { value: "onTrack", label: "All classes compliant" },
];
const sortOptions: { value: Sort; label: string }[] = [
  { value: "name", label: "Faculty name A–Z" },
  { value: "progress", label: "Lowest progress first" },
  { value: "classes", label: "Most classes first" },
];
const EMPTY: CourseSectionSummary[] = [];

const fmt = (n: number) => new Intl.NumberFormat("en", { maximumFractionDigits: 1 }).format(n);
const pct = (confirmed: number, required: number) => (required > 0 ? (confirmed / required) * 100 : null);

function initials(name: string) {
  const parts = name.replace(/[.,]/g, " ").trim().split(/\s+/).filter(Boolean);
  if (!parts.length) return "?";
  return (parts[0][0] + (parts.length > 1 ? parts[parts.length - 1][0] : "")).toUpperCase();
}

function groupByFaculty(sections: CourseSectionSummary[]): FacultyGroup[] {
  const map = new Map<string, FacultyGroup>();
  for (const s of sections) {
    const key = s.facultyId ?? "__unassigned";
    let g = map.get(key);
    if (!g) {
      g = {
        key, name: s.faculty ?? "No faculty assigned", assigned: !!s.facultyId, sections: [],
        confirmed: 0, required: 0, percent: null,
        counts: { Compliant: 0, AtRisk: 0, NonCompliant: 0, none: 0 }, worst: "Compliant",
      };
      map.set(key, g);
    }
    g.sections.push(s);
    const status: Status | "none" = s.compliance?.status ?? "none";
    g.counts[status]++;
    if (STATUS_RANK[status] > STATUS_RANK[g.worst]) g.worst = status;
    g.confirmed += s.compliance?.confirmedHoursTotal ?? 0;
    g.required += s.compliance?.requiredHours ?? 0;
  }
  for (const g of map.values()) {
    g.percent = pct(g.confirmed, g.required);
    g.sections.sort((a, b) => a.subject.code.localeCompare(b.subject.code) || a.sectionCode.localeCompare(b.sectionCode, undefined, { numeric: true }));
  }
  return [...map.values()];
}

function ProgressBar({ percent, status, label }: { percent: number | null; status: Status | "none"; label: string }) {
  const width = percent === null ? 0 : Math.min(100, percent);
  return (
    <div className={`fp-bar fp-tone-${status}`} role="meter" aria-label={label}
      aria-valuemin={0} aria-valuemax={100} aria-valuenow={percent === null ? undefined : Math.round(width)}
      aria-valuetext={percent === null ? "No progress recorded" : `${fmt(percent)}% complete`}>
      <span style={{ width: `${width}%` }} />
    </div>
  );
}

function StatusPill({ status }: { status: Status | "none" }) {
  return <span className={`fp-pill fp-tone-${status}`}><span aria-hidden="true" />{STATUS_LABEL[status]}</span>;
}

export function FacultyProgressPage() {
  const { role } = useRole();
  const allowed = canAccess(role, "/faculty-progress");
  const canOpenCourse = canAccess(role, "/courses");

  const [ayId, setAyId] = useState<string>("");
  const [search, setSearch] = useState("");
  const [filter, setFilter] = useState<Filter>("all");
  const [sort, setSort] = useState<Sort>("name");
  const [open, setOpen] = useState<Set<string>>(new Set());

  const yearsQuery = useQuery({ queryKey: ["faculty-progress", "years"], queryFn: getAcademicYears, enabled: allowed, staleTime: 60_000, retry: false });
  const years = yearsQuery.data ?? [];
  useEffect(() => {
    if (!ayId && years.length) setAyId(String((years.find(y => y.isActive) ?? years[0]).ayId));
  }, [years, ayId]);

  const sectionsQuery = useQuery({
    queryKey: ["faculty-progress", "sections", ayId],
    queryFn: () => getCourseSections(ayId ? { ayId: Number(ayId) } : undefined),
    enabled: allowed && (!!ayId || yearsQuery.isError || (yearsQuery.isSuccess && years.length === 0)),
    staleTime: 60_000, retry: false,
  });
  const sections = sectionsQuery.data ?? EMPTY;
  const groups = useMemo(() => groupByFaculty(sections), [sections]);

  const totals = useMemo(() => {
    const confirmed = groups.reduce((n, g) => n + g.confirmed, 0);
    const required = groups.reduce((n, g) => n + g.required, 0);
    const count = (st: Status) => groups.reduce((n, g) => n + g.counts[st], 0);
    return {
      faculty: groups.filter(g => g.assigned).length,
      classes: sections.length,
      confirmed, required, percent: pct(confirmed, required),
      onTrack: count("Compliant"), atRisk: count("AtRisk"), behind: count("NonCompliant"),
    };
  }, [groups, sections.length]);

  const rows = useMemo(() => {
    const q = search.trim().toLocaleLowerCase();
    return groups
      .filter(g => filter === "all"
        || (filter === "attention" && (g.counts.AtRisk + g.counts.NonCompliant) > 0)
        || (filter === "onTrack" && g.counts.Compliant === g.sections.length))
      .map(g => {
        if (!q || g.name.toLocaleLowerCase().includes(q)) return g;
        const matching = g.sections.filter(s => [s.sectionCode, s.subject.code, s.subject.title].some(v => v.toLocaleLowerCase().includes(q)));
        return matching.length ? { ...g, sections: matching, totalClasses: g.sections.length } : null;
      })
      .filter((g): g is FacultyGroup => g !== null)
      .sort((a, b) => {
        if (a.assigned !== b.assigned) return a.assigned ? -1 : 1; // unassigned classes last
        if (sort === "progress") return (a.percent ?? -1) - (b.percent ?? -1) || a.name.localeCompare(b.name);
        if (sort === "classes") return b.sections.length - a.sections.length || a.name.localeCompare(b.name);
        return a.name.localeCompare(b.name, undefined, { sensitivity: "base" });
      });
  }, [groups, search, filter, sort]);

  // While searching for a subject or section, open the faculty cards that matched by class.
  const searching = search.trim() !== "";
  const isOpen = (key: string) => open.has(key) || searching;
  const toggle = (key: string) => setOpen(prev => {
    const next = new Set(prev);
    if (next.has(key)) next.delete(key); else next.add(key);
    return next;
  });
  const allOpen = rows.length > 0 && rows.every(g => open.has(g.key));
  const ay = years.find(y => String(y.ayId) === ayId);

  if (!allowed) return <Restricted path="/faculty-progress" title="Faculty Progress is restricted" />;

  return (
    <div className="fp-page">
      <header className="fp-heading">
        <div>
          <p className="fp-eyebrow">MONITORING / FACULTY LAB HOURS</p>
          <h1>Faculty Progress</h1>
          <p>See how many laboratory hours each faculty member has completed for every class they teach this semester.</p>
        </div>
        <div className="fp-heading-actions">
          <SearchableSelect
            ariaLabel="Semester"
            value={ayId}
            onValueChange={v => { setAyId(v); setOpen(new Set()); }}
            options={years.map(y => ({ value: String(y.ayId), label: `${semesterName(y)}${y.isActive ? " (active)" : ""}` }))}
            placeholder={yearsQuery.isPending ? "Loading semesters…" : "Choose semester"}
            leadingIcon={<GraduationCap size={15} />}
            searchPlaceholder="Search semesters…"
          />
          <button className="fp-btn" onClick={() => void sectionsQuery.refetch()} disabled={sectionsQuery.isFetching}>
            <RefreshCw size={14} className={sectionsQuery.isFetching ? "fp-spin" : ""} /> Refresh
          </button>
        </div>
      </header>

      {sectionsQuery.isError ? (
        <div className="fp-state" role="alert">
          <CircleAlert size={28} />
          <h3>Faculty progress could not be loaded</h3>
          <p>Check that the server is running, then try again.</p>
          <button className="fp-btn" onClick={() => void sectionsQuery.refetch()}>Try again</button>
        </div>
      ) : (
        <>
          <section className="fp-summary" aria-label="Semester summary">
            <div className="fp-tile">
              <span className="fp-tile-icon"><Users size={16} /></span>
              <div><strong>{sectionsQuery.isPending ? "—" : totals.faculty}</strong><span>Faculty with classes</span></div>
            </div>
            <div className="fp-tile">
              <span className="fp-tile-icon"><BookOpen size={16} /></span>
              <div><strong>{sectionsQuery.isPending ? "—" : totals.classes}</strong><span>Classes this semester</span></div>
            </div>
            <div className="fp-tile fp-tile-wide">
              <span className="fp-tile-icon"><Clock size={16} /></span>
              <div className="fp-tile-grow">
                <strong>{sectionsQuery.isPending ? "—" : `${fmt(totals.confirmed)} / ${fmt(totals.required)} hrs`}</strong>
                <span>Confirmed lab hours, all classes{totals.percent !== null ? ` · ${fmt(totals.percent)}%` : ""}</span>
                <ProgressBar percent={totals.percent} status="Compliant" label="Overall confirmed lab hours" />
              </div>
            </div>
            <div className="fp-tile fp-tile-status">
              <div><StatusPill status="Compliant" /><strong>{totals.onTrack}</strong></div>
              <div><StatusPill status="AtRisk" /><strong>{totals.atRisk}</strong></div>
              <div><StatusPill status="NonCompliant" /><strong>{totals.behind}</strong></div>
            </div>
          </section>

          <div className="fp-toolbar">
            <nav className="fp-filters" aria-label="Filter faculty">
              {filters.map(f => (
                <button key={f.value} className={filter === f.value ? "is-active" : ""} aria-pressed={filter === f.value} onClick={() => setFilter(f.value)}>
                  {f.label}
                </button>
              ))}
            </nav>
            <label className="fp-search">
              <Search size={15} />
              <input type="search" aria-label="Search faculty, subject or section" placeholder="Search faculty, subject or section…" value={search} onChange={e => setSearch(e.target.value)} />
              {search && <button aria-label="Clear search" onClick={() => setSearch("")}><X size={14} /></button>}
            </label>
            <SearchableSelect ariaLabel="Sort faculty" value={sort} onValueChange={setSort} options={sortOptions} leadingIcon={<ArrowDownWideNarrow size={15} />} searchPlaceholder="Search sorting options…" />
          </div>

          <div className="fp-list-head">
            <span role="status">
              {sectionsQuery.isPending ? "Loading…" : `${rows.length} ${rows.length === 1 ? "faculty member" : "faculty members"}${ay ? ` · ${semesterName(ay)}` : ""}`}
            </span>
            {rows.length > 0 && !searching && (
              <button className="fp-link" onClick={() => setOpen(allOpen ? new Set() : new Set(rows.map(g => g.key)))}>
                {allOpen ? "Collapse all" : "Expand all"}
              </button>
            )}
          </div>

          {sectionsQuery.isPending ? (
            <div className="fp-skeleton" role="status"><span className="sr-only">Loading faculty progress</span>
              {Array.from({ length: 4 }, (_, i) => <div key={i} aria-hidden="true" />)}
            </div>
          ) : rows.length === 0 ? (
            <div className="fp-state">
              <ShieldCheck size={28} />
              <h3>{groups.length ? "No faculty match your search or filter" : "No classes for this semester"}</h3>
              <p>{groups.length ? "Try another name, subject or section, or show all faculty." : "Import class lists or choose another semester."}</p>
              {groups.length > 0 && <button className="fp-btn" onClick={() => { setSearch(""); setFilter("all"); }}>Show all faculty</button>}
            </div>
          ) : (
            <ul className="fp-list">
              {rows.map(g => {
                const expanded = isOpen(g.key);
                const panelId = `fp-panel-${g.key}`;
                return (
                  <li key={g.key} className={`fp-card ${expanded ? "is-open" : ""} ${g.assigned ? "" : "is-unassigned"}`}>
                    <button className="fp-card-head" aria-expanded={expanded} aria-controls={panelId} onClick={() => toggle(g.key)}>
                      <span className="fp-avatar" aria-hidden="true">{g.assigned ? initials(g.name) : <UserRound size={16} />}</span>
                      <span className="fp-card-name">
                        <strong>{g.name}</strong>
                        <small>{g.totalClasses !== undefined && g.totalClasses !== g.sections.length
                          ? `${g.sections.length} of ${g.totalClasses} classes shown`
                          : `${g.sections.length} ${g.sections.length === 1 ? "class" : "classes"}`}</small>
                      </span>
                      <span className="fp-card-progress">
                        <span className="fp-card-hours">
                          <strong>{g.percent === null ? "—" : `${fmt(g.percent)}%`}</strong>
                          <small>{fmt(g.confirmed)} / {fmt(g.required)} hrs</small>
                        </span>
                        <ProgressBar percent={g.percent} status={g.worst} label={`${g.name}: confirmed lab hours`} />
                      </span>
                      <span className="fp-card-counts">
                        {(["NonCompliant", "AtRisk", "Compliant", "none"] as const).filter(st => g.counts[st] > 0).map(st => (
                          <span key={st} className={`fp-count fp-tone-${st}`} title={STATUS_LABEL[st]}>
                            {g.counts[st]} {STATUS_LABEL[st].toLowerCase()}
                          </span>
                        ))}
                      </span>
                      <ChevronDown size={18} className="fp-chevron" aria-hidden="true" />
                    </button>

                    {expanded && (
                      <div id={panelId} className="fp-courses">
                        <table>
                          <caption className="sr-only">Classes of {g.name}</caption>
                          <thead>
                            <tr>
                              <th scope="col">Subject</th>
                              <th scope="col">Section</th>
                              <th scope="col">Hours completed</th>
                              <th scope="col">Progress</th>
                              <th scope="col">Hours left</th>
                              <th scope="col">Status</th>
                            </tr>
                          </thead>
                          <tbody>
                            {g.sections.map(s => {
                              const confirmed = s.compliance?.confirmedHoursTotal ?? 0;
                              const required = s.compliance?.requiredHours ?? 0;
                              const p = s.compliance ? pct(confirmed, required) : null;
                              const status: Status | "none" = s.compliance?.status ?? "none";
                              return (
                                <tr key={s.sectionId}>
                                  <td data-label="Subject">
                                    <strong className="fp-subject">{s.subject.title}</strong>
                                    <small>{s.subject.code} · {s.term}</small>
                                  </td>
                                  <td data-label="Section">
                                    {canOpenCourse
                                      ? <Link to={`/courses/${s.sectionId}`} className="fp-section-link">{s.sectionCode}</Link>
                                      : <span className="fp-section">{s.sectionCode}</span>}
                                  </td>
                                  <td data-label="Hours completed">
                                    {s.compliance ? <><strong>{fmt(confirmed)}</strong> / {fmt(required)} hrs</> : <span className="fp-muted">—</span>}
                                  </td>
                                  <td data-label="Progress" className="fp-progress-cell">
                                    <ProgressBar percent={p} status={status} label={`${s.subject.code} ${s.sectionCode}: progress`} />
                                    <small>{p === null ? "No hours recorded" : `${fmt(p)}%`}</small>
                                  </td>
                                  <td data-label="Hours left">
                                    {s.compliance ? <span className={required - confirmed > 0 ? "fp-left" : "fp-done"}>{required - confirmed > 0 ? `${fmt(required - confirmed)} hrs` : "Complete"}</span> : <span className="fp-muted">—</span>}
                                  </td>
                                  <td data-label="Status"><StatusPill status={status} /></td>
                                </tr>
                              );
                            })}
                          </tbody>
                        </table>
                      </div>
                    )}
                  </li>
                );
              })}
            </ul>
          )}

          <footer className="fp-footer">
            <ShieldCheck size={13} /> Only confirmed laboratory sessions count toward a class's hours.
          </footer>
        </>
      )}
    </div>
  );
}
