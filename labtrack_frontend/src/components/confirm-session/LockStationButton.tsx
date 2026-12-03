import { useEffect, useState } from "react";
import { Lock } from "lucide-react";
import { lockStation } from "@/api/pinStation";
import type { LaboratorySummary } from "@/api/laboratories";
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import { snackbar } from "@/utils/snackbar";

/**
 * Locks this computer to Faculty PIN mode for one laboratory. The staff session is replaced by a
 * station token that can only confirm today's classes in that lab with a faculty PIN.
 */
export function LockStationButton({ labs, defaultLabId, disabled }: { labs: LaboratorySummary[]; defaultLabId: number | ""; disabled?: boolean }) {
  const [open, setOpen] = useState(false);
  const [labId, setLabId] = useState<number | "">("");
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    if (open) setLabId(defaultLabId !== "" ? defaultLabId : labs.length === 1 ? labs[0].labId : "");
  }, [open, defaultLabId, labs]);

  const lock = async () => {
    if (labId === "") return;
    setBusy(true);
    try {
      await lockStation(labId);
      window.location.replace("/pin-station");
    } catch (e) {
      snackbar.error(e instanceof Error ? e.message : "Could not lock this computer.");
      setBusy(false);
    }
  };

  return (
    <>
      <button type="button" className="confirm-reload confirm-lock" disabled={disabled} onClick={() => setOpen(true)}>
        <Lock size={14} /> Lock for faculty PIN
      </button>
      <Dialog open={open} onOpenChange={(o) => !busy && setOpen(o)}>
        <DialogContent className="max-w-md">
          <DialogHeader>
            <DialogTitle>Lock for faculty PIN</DialogTitle>
            <DialogDescription>
              This computer will show only today's classes in the laboratory you choose, for faculty to confirm with their PIN.
              Virtual sessions, final confirmation and attendance changes are blocked until a staff member unlocks it with their own password.
            </DialogDescription>
          </DialogHeader>
          <label className="flex flex-col gap-1.5 text-sm">
            <span className="text-muted-foreground">Laboratory</span>
            <select className="h-10 rounded-md border px-3" value={labId} onChange={(e) => setLabId(e.target.value ? Number(e.target.value) : "")} disabled={busy}>
              <option value="">Choose the laboratory of this computer</option>
              {labs.map((l) => <option key={l.labId} value={l.labId}>{l.name} ({l.roomCode})</option>)}
            </select>
          </label>
          <DialogFooter>
            <button type="button" className="confirm-reload" onClick={() => setOpen(false)} disabled={busy}>Cancel</button>
            <button type="button" className="confirm-reload confirm-lock is-primary" onClick={lock} disabled={busy || labId === ""}>
              <Lock size={14} /> {busy ? "Locking…" : "Lock now"}
            </button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </>
  );
}
