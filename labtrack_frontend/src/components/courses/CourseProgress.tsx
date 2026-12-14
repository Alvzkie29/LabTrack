import type { Compliance } from "@/api/courseSections";

import { Progress } from "@/components/ui/progress";
import { formatProgressPercent, hoursCompletionPercent } from "@/utils/progress";

export type CourseStatus = Compliance["status"] | "Unassessed";
export const courseStatusLabels: Record<CourseStatus, string> = { Compliant: "Compliant", AtRisk: "At Risk", NonCompliant: "Non-Compliant", Unassessed: "Not assessed" };
export function courseProgress(compliance: Compliance | null | undefined, knownRequired?: number) {
  const confirmed = compliance && Number.isFinite(compliance.confirmedHoursTotal) ? compliance.confirmedHoursTotal : null;
  const required = compliance && Number.isFinite(compliance.requiredHours) ? compliance.requiredHours : knownRequired !== undefined && Number.isFinite(knownRequired) ? knownRequired : null;
  const completion = confirmed !== null && required !== null ? hoursCompletionPercent(confirmed, required) : null;
  const percent = completion === null ? null : Math.round(Math.max(0, completion) * 10) / 10;
  return { confirmed, required, percent, completion, remaining: confirmed !== null && required !== null ? Math.max(0, required - confirmed) : null };
}
export const hoursLabel = (value: number | null) => value === null ? "—" : String(Math.round(value * 10) / 10);
export function CourseStatusBadge({ status }: { status?: Compliance["status"] | null }) {
  const key = status ?? "Unassessed";
  return <span className={`course-status course-status-${key}`}><span aria-hidden="true" />{courseStatusLabels[key]}</span>;
}
export function CourseProgress({ compliance, knownRequired, showHours = false }: { compliance?: Compliance | null; knownRequired?: number; showHours?: boolean }) {
  const value = courseProgress(compliance, knownRequired);
  const description = value.confirmed === null ? "No compliance record" : value.required === 0 ? "No required hours" : value.completion === null ? "Progress unavailable" : `${formatProgressPercent(Math.max(0, value.completion))} complete`;
  return <div className="course-progress">
    {showHours && <p className="course-progress-hours"><strong>{hoursLabel(value.confirmed)}</strong><span>/ {hoursLabel(value.required)} verified hours</span></p>}
    <Progress value={value.completion} label="Confirmed laboratory hours progress"
      valueText={value.confirmed !== null && value.required !== null ? `${value.confirmed} of ${value.required} confirmed laboratory hours; ${description}` : description} />
    <span className="course-progress-caption">{description}</span>
  </div>;
}
