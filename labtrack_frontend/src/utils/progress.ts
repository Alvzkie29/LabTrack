
// Percentage cutoffs used by CHED (ChedComplianceProgress.RecomputeStatus).
export const PROGRESS_THRESHOLDS = {
  completed: 100,
  atRisk: 75,
} as const;

export function hoursCompletionPercent(confirmed: number, required: number): number | null {
  if (required <= 0 || !Number.isFinite(required)) return null;
  const percent = (confirmed / required) * 100;
  return Number.isFinite(percent) ? percent : null;
}

export function progressPresentation(value: number | null | undefined) {
  if (value == null || !Number.isFinite(value)) return { fill: 0, tone: "unavailable", percent: null } as const;
  const fill = Math.min(100, Math.max(0, value));
  // Allow for floating-point noise when decimal laboratory hours land on a cutoff.
  if (value >= PROGRESS_THRESHOLDS.completed) return { fill, tone: "completed", percent: value } as const;
  if (value >= PROGRESS_THRESHOLDS.atRisk - Number.EPSILON * PROGRESS_THRESHOLDS.atRisk) {
    return { fill, tone: "at-risk", percent: value } as const;
  }
  return { fill, tone: "incomplete", percent: value } as const;
}

export function formatProgressPercent(value: number, digits = 1) {
  const { tone } = progressPresentation(value);
  // Keep enough precision for the label to reflect the bar's cutoff and any overage.
  for (const display of [Number(value.toFixed(digits)), Number(value.toPrecision(15))]) {
    if (progressPresentation(display).tone === tone && (value <= 100 || display > 100)) return `${display}%`;
  }
  return `${value}%`;
}
