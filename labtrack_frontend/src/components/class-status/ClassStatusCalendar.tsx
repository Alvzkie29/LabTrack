import { useState } from "react";
import { CalendarDays, CalendarX2, Clock3, Eye, EyeOff } from "lucide-react";
import type { StatusWeek } from "@/api/sessionStatus";
import { dateLabel, dayClosure, meetingTone, placeDay, StatusBadge, timelineLayout, timeLabel, type CalendarMeeting } from "./calendar-data";

interface Props { week: StatusWeek; meetings: CalendarMeeting[]; selectedId: string | null; onSelect: (meeting: CalendarMeeting, element: HTMLElement) => void; day: string; onDayChange: (day: string) => void; view: "week" | "day"; today: string; }
function MeetingCard({ meeting, selected, onSelect, compact = false }: { meeting: CalendarMeeting; selected: boolean; onSelect: Props["onSelect"]; compact?: boolean }) {
  const label = `${meeting.row.subjectCode}, section ${meeting.row.sectionCode}, ${dateLabel(meeting.cell.date)}, ${meeting.start === null ? "time unavailable" : `${timeLabel(meeting.start)} to ${timeLabel(meeting.end!)}`}, ${meeting.cell.status ?? "unmarked"}${meeting.cell.awaitingFinal ? ", awaiting final confirmation" : ""}`;
  return <button type="button" className={`cs-meeting cs-meeting-${meetingTone(meeting.cell)} ${selected ? "is-selected" : ""} ${compact ? "is-compact" : ""}`} aria-label={label} aria-expanded={selected} title={label} onClick={e => onSelect(meeting, e.currentTarget)}>
    <span className="cs-meeting-title">
      <strong>{meeting.row.subjectCode}</strong>
      <small>{meeting.row.sectionCode}</small>
    </span>
    <span className="cs-meeting-time">{meeting.start === null ? "Time unavailable" : `${timeLabel(meeting.start)}–${timeLabel(meeting.end!)}`}</span>
    {!compact && <span className="cs-meeting-faculty">{meeting.row.faculty ?? "Faculty unassigned"}</span>}
    <span className="cs-meeting-status">
      <StatusBadge cell={meeting.cell} />{meeting.cell.awaitingFinal && <small>Awaiting final</small>}{meeting.makeUp && <small>Make-up</small>}</span>
  </button>;
}
export function ClassStatusCalendar({ week, meetings, selectedId, onSelect, day, onDayChange, view, today }: Props) {
  // Days closed for every class (Term Break, Holiday...) show as one merged block, like the office's sheet.
  // "Show classes" opens the day's cards again, to change one class.
  const [opened, setOpened] = useState<string[]>([]);
  const closures = new Map(week.days.map(date => [date, dayClosure(meetings, date)]));
  const closedNow = (date: string) => !!closures.get(date) && !opened.includes(date);
  const toggle = (date: string) => setOpened(list => list.includes(date) ? list.filter(d => d !== date) : [...list, date]);
  const layout = timelineLayout(meetings); const placed = new Map(week.days.map(date => [date, placeDay(meetings.filter(m => m.cell.date === date && (!closedNow(date) || m.cell.source === "confirmation")))]));
  const unknown = meetings.filter(m => m.start === null || m.end === null);
  const selectedDay = week.days.includes(day) ? day : week.days[0];
  const dayMeetings = meetings.filter(m => m.cell.date === selectedDay).sort((a, b) => (a.start ?? Infinity) - (b.start ?? Infinity) || a.row.sectionCode.localeCompare(b.row.sectionCode));
  const template = `88px ${week.days.map(date => `minmax(${Math.max(185, Math.max(1, ...(placed.get(date) ?? []).map(e => e.lanes)) * 150)}px,1fr)`).join(" ")}`;
  return <div className={`cs-calendar-content ${view === "day" ? "is-day-view" : ""}`}>
    <div className="cs-day-agenda">
      <nav className="cs-day-navigation" aria-label="Choose calendar day">{week.days.map(date =>
        <button key={date} type="button" aria-pressed={date === selectedDay} className={date === selectedDay ? "is-active" : ""} onClick={() => onDayChange(date)}>
          <span>{dateLabel(date, { weekday: "short" })}</span>
          <strong className={date === today ? "is-today" : ""}>{dateLabel(date, { day: "numeric" })}</strong>
        </button>)}</nav>
      <h3>{dateLabel(selectedDay)}</h3>
      {closures.get(selectedDay) && <div className="cs-day-closure-banner"><CalendarX2 size={16} /><strong>{closures.get(selectedDay)!.status}</strong><span>{closures.get(selectedDay)!.note ?? `All ${closures.get(selectedDay)!.count} classes in this laboratory`}</span></div>}
      {dayMeetings.length ? <div className="cs-agenda-list">{dayMeetings.map(meeting =>
        <div key={meeting.id} className="cs-agenda-entry">
          <span className="cs-agenda-time">{meeting.start === null ? <Clock3 size={16} /> : timeLabel(meeting.start)}</span>
          <MeetingCard meeting={meeting} selected={selectedId === meeting.id} onSelect={onSelect} />
        </div>)}</div> : <div className="cs-day-empty">
        <CalendarDays size={24} />
        <p>No laboratory meetings are scheduled for this day.</p>
      </div>}
    </div>
    <div className="cs-week-timeline">
      {unknown.length > 0 && <div className="cs-unknown-times">
        <h3>
          <Clock3 size={14} /> Meetings with unavailable times</h3>
        <p>The weekly status records remain available. Reload meeting times to position these meetings on the timeline.</p>
        <div>{unknown.map(meeting =>
          <button key={meeting.id} type="button" onClick={e => onSelect(meeting, e.currentTarget)}>{dateLabel(meeting.cell.date, { weekday: "short" })} · {meeting.row.subjectCode} · {meeting.row.sectionCode}<StatusBadge cell={meeting.cell} />
          </button>)}</div>
      </div>}
      {layout && <div className="cs-calendar-scroll" tabIndex={0} role="region" aria-label="Monday to Friday laboratory calendar">
        <div className="cs-calendar-grid" style={{ gridTemplateColumns: template }}>
          <div className="cs-timezone">PHT</div>{week.days.map(date =>
            <div className={`cs-day-heading ${date === today ? "is-today" : ""}`} key={date}>
              <span>{dateLabel(date, { weekday: "long" })}</span>
              <strong>{dateLabel(date, { day: "numeric" })}</strong>
              {closures.get(date) && opened.includes(date) && <button type="button" className="cs-closure-toggle" onClick={() => toggle(date)} title={`Show ${dateLabel(date, { weekday: "long" })} as ${closures.get(date)!.status} again`}><EyeOff size={12} />{closures.get(date)!.status}</button>}
            </div>)}
          <div className="cs-time-axis" style={{ height: layout.height + 16 }}>{layout.times.map((time, index) =>
            <span key={time} style={{ top: layout.offsets.get(time), transform: index === 0 ? "none" : "translateY(-50%)" }}>{timeLabel(time)}</span>)}</div>
          {week.days.map(date =>
            <div className={`cs-day-track ${date === today ? "is-today" : ""}`} key={date} style={{ height: layout.height + 16 }}>{layout.times.map(time =>
              <span key={time} className="cs-grid-line" style={{ top: layout.offsets.get(time) }} />)}{closedNow(date) && (() => {
                const c = closures.get(date)!;
                // Put the label in the largest stretch of the day not covered by a confirmed class's card.
                const busy = (placed.get(date) ?? []).map(({ meeting }) => [layout.offsets.get(meeting.start!)!, layout.offsets.get(meeting.end!)!] as const).sort((a, b) => a[0] - b[0]);
                let gap = { top: 0, size: 0 }, cursor = 0;
                for (const [from, to] of [...busy, [layout.height + 16, layout.height + 16] as const]) { if (from - cursor > gap.size) gap = { top: cursor, size: from - cursor }; cursor = Math.max(cursor, to); }
                const labelTop = gap.top + (gap.size > 420 ? 40 : Math.max(8, gap.size / 2 - 90));
                return <div className="cs-day-closure" role="group" aria-label={`${dateLabel(date)}: ${c.status} for all ${c.count} classes`}>
                <div className="cs-day-closure-label" style={{ top: labelTop }}>
                  <CalendarX2 size={22} />
                  <strong>{c.status}</strong>
                  {c.note && <span className="cs-day-closure-note">{c.note}</span>}
                  <span className="cs-day-closure-count">{c.confirmed ? `${c.count} class${c.count === 1 ? "" : "es"} · ${c.confirmed} confirmed class${c.confirmed === 1 ? "" : "es"} still shown` : `All ${c.count} class${c.count === 1 ? "" : "es"} in this laboratory`}</span>
                  <button type="button" onClick={() => toggle(date)}><Eye size={13} />Show classes</button>
                </div>
              </div>; })()}{(placed.get(date) ?? []).map(({ meeting, lane, lanes }) => {
const top = layout.offsets.get(meeting.start!)!; const height = layout.offsets.get(meeting.end!)! - top - 5; return <div className="cs-event-position" key={meeting.id} style={{ top: top + 3, height, left: `calc(${lane / lanes * 100}% + 4px)`, width: `calc(${100 / lanes}% - 8px)` }}>
                  <MeetingCard meeting={meeting} selected={selectedId === meeting.id} onSelect={onSelect} compact={height < 115} />
                </div>
})}</div>)}
        </div>
      </div>}
    </div>
  </div>;
}
