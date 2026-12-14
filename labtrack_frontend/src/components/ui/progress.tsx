import { cn } from "@/utils/utils";
import { formatProgressPercent, progressPresentation } from "@/utils/progress";
import "./progress.css";

interface ProgressProps {
  value: number | null;
  label: string;
  valueText?: string;
  className?: string;
}

export function Progress({ value, label, valueText, className }: ProgressProps) {
  const { fill, tone, percent } = progressPresentation(value);
  const trackClass = cn("progress-track", className);
  if (percent === null) {
    return <div className={trackClass} role="img" aria-label={`${label}: ${valueText ?? "Progress unavailable"}`} />;
  }
  return (
    <div className={trackClass} data-progress-tone={tone} role="meter" aria-label={label}
      aria-valuemin={0} aria-valuemax={100} aria-valuenow={fill}
      aria-valuetext={valueText ?? `${formatProgressPercent(percent)} complete`}>
      <span className="progress-fill" style={{ width: `${fill}%` }} />
    </div>
  );
}
