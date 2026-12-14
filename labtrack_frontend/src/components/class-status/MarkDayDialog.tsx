import { useEffect, useState } from "react";
import { CalendarX2, Loader2 } from "lucide-react";
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import { markDayStatus } from "@/api/sessionStatus";
import { ApiError } from "@/api/client";
import { snackbar } from "@/utils/snackbar";

import { DAY_WIDE_STATUSES as DAY_WIDE } from "./calendar-data";

const longDate = (iso: string) => iso
  ? new Intl.DateTimeFormat("en-US", { weekday: "long", month: "long", day: "numeric", year: "numeric" }).format(new Date(`${iso}T00:00:00`))
  : "";

interface Props {
  ayId: number;
  labs: { labId: number; name: string; roomCode: string }[];
  statuses: string[];
  defaultDate: string;
  defaultLabId?: number;
  disabled?: boolean;
  onDone: () => Promise<unknown> | void;
}

/**
 * Marks every class meeting on one date with one status, like the merged "TERM BREAK" column of
 * the office's sheet. Custodian and Administrator only; Lab Assistants mark single meetings.
 */
export function MarkDayDialog({ ayId, labs, statuses, defaultDate, defaultLabId, disabled, onDone }: Props) {
  const [open, setOpen] = useState(false);
  const [busy, setBusy] = useState(false);
  const [date, setDate] = useState(defaultDate);
  const [labId, setLabId] = useState<string>("all");
  const [status, setStatus] = useState("Term Break");
  const [note, setNote] = useState("");
  const [clear, setClear] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (!open) return;
    setDate(defaultDate); setLabId("all"); setStatus("Term Break"); setNote(""); setClear(false); setError(null);
  }, [open, defaultDate, defaultLabId]);

  const options = [...DAY_WIDE.filter(s => statuses.includes(s)), ...statuses.filter(s => !DAY_WIDE.includes(s))];
  const needsNote = !clear && status === "Others" && !note.trim();
  const where = labId === "all" ? "every laboratory" : labs.find(l => String(l.labId) === labId)?.roomCode ?? "the laboratory";

  async function submit() {
    if (!date || needsNote) return;
    setBusy(true); setError(null);
    try {
      const r = await markDayStatus({ ayId, date, labId: labId === "all" ? null : Number(labId), status, note: note.trim() || undefined, clear });
      await onDone();
      const skipped = r.skippedConfirmed.length ? ` ${r.skippedConfirmed.length} confirmed class${r.skippedConfirmed.length === 1 ? " was" : "es were"} left as they are (${r.skippedConfirmed.join(", ")}).` : "";
      if (clear) snackbar.success(`${status} removed from ${r.cleared} class meeting${r.cleared === 1 ? "" : "s"}.${skipped}`);
      else if (r.meetings === 0) snackbar.warning(`No class meets in ${where} on ${longDate(date)}.`);
      else snackbar.success(`${status} marked for ${r.marked + r.replaced} class meeting${r.marked + r.replaced === 1 ? "" : "s"}${r.replaced ? ` (${r.replaced} changed from another status)` : ""}.${skipped}`);
      setOpen(false);
    } catch (e) {
      setError(e instanceof ApiError ? e.message : "Could not save. Nothing was changed.");
    } finally { setBusy(false); }
  }

  return <>
    <button type="button" className="cs-primary cs-mark-day" disabled={disabled} onClick={() => setOpen(true)}>
      <CalendarX2 size={15} />Mark Whole Day
    </button>
    <Dialog open={open} onOpenChange={o => !busy && setOpen(o)}>
      <DialogContent className="max-w-md">
        <DialogHeader>
          <DialogTitle>{clear ? "Clear a whole day" : "Mark a whole day"}</DialogTitle>
          <DialogDescription>
            {clear
              ? "Removes the chosen status from every class meeting that day. Other statuses are left alone."
              : "Gives every class meeting that day the same status, for example a term break or a holiday. Classes already confirmed that day keep their confirmation."}
          </DialogDescription>
        </DialogHeader>
        <div className="flex flex-col gap-3 text-sm">
          <div className="flex gap-2" role="radiogroup" aria-label="Mark or clear">
            <button type="button" role="radio" aria-checked={!clear} className={`cs-mode ${!clear ? "is-active" : ""}`} onClick={() => setClear(false)} disabled={busy}>Mark the day</button>
            <button type="button" role="radio" aria-checked={clear} className={`cs-mode ${clear ? "is-active" : ""}`} onClick={() => setClear(true)} disabled={busy}>Clear the day</button>
          </div>
          <label className="flex flex-col gap-1.5">
            <span className="text-muted-foreground">Date</span>
            <input type="date" className="h-10 rounded-md border px-3" value={date} onChange={e => setDate(e.target.value)} disabled={busy} />
          </label>
          <label className="flex flex-col gap-1.5">
            <span className="text-muted-foreground">Laboratory</span>
            <select className="h-10 rounded-md border px-3" value={labId} onChange={e => setLabId(e.target.value)} disabled={busy}>
              <option value="all">All laboratories</option>
              {labs.map(l => <option key={l.labId} value={l.labId}>{l.roomCode} · {l.name}</option>)}
            </select>
          </label>
          <label className="flex flex-col gap-1.5">
            <span className="text-muted-foreground">{clear ? "Status to remove" : "Status"}</span>
            <select className="h-10 rounded-md border px-3" value={status} onChange={e => setStatus(e.target.value)} disabled={busy}>
              {options.map(s => <option key={s} value={s}>{s}</option>)}
            </select>
          </label>
          {!clear && <label className="flex flex-col gap-1.5">
            <span className="text-muted-foreground">Note {status === "Others" ? "(required)" : "(optional)"}</span>
            <input className="h-10 rounded-md border px-3" maxLength={300} value={note} onChange={e => setNote(e.target.value)} placeholder="e.g. Memo No. 12, s. 2026" disabled={busy} />
          </label>}
          {date && <p className="rounded-md bg-muted px-3 py-2">
            {clear ? <>Remove <b>{status}</b> from every class in <b>{where}</b> on <b>{longDate(date)}</b>.</>
              : <>Every class in <b>{where}</b> on <b>{longDate(date)}</b> will be marked <b>{status}</b>. A class already marked with another status gets this one instead.</>}
          </p>}
          {error && <p className="text-destructive" role="alert">{error}</p>}
        </div>
        <DialogFooter>
          <button type="button" className="cs-current-week" onClick={() => setOpen(false)} disabled={busy}>Cancel</button>
          <button type="button" className="cs-primary" onClick={() => void submit()} disabled={busy || !date || needsNote}>
            {busy && <Loader2 size={15} className="cs-spin" />}{clear ? "Clear day" : "Mark day"}
          </button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  </>;
}
