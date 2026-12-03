/**
 * The locked Faculty PIN screen on the Master PC. Faculty pick today's class, their name and enter
 * their PIN; nothing else in LabTrack can be reached from here, and the server refuses the station
 * token everywhere except the PIN station endpoints. Staff leave with their own credentials.
 */
import { useCallback, useEffect, useMemo, useState, type FormEvent } from "react";
import { Navigate } from "react-router-dom";
import { CheckCircle2, Clock, Delete, KeyRound, Lock, RefreshCw, Users } from "lucide-react";
import { ApiError } from "@/api/client";
import {
  getStation, getStationFaculty, getStationToday, stationChangePin, stationConfirm, stationExpired, unlockStation,
  type StationClass, type StationFaculty, type StationToday,
} from "@/api/pinStation";
import { Dialog, DialogContent, DialogDescription, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import "./pin-station.css";

const PIN_MAX = 6;
const message = (e: unknown) => (e instanceof ApiError || e instanceof Error ? e.message : "Something went wrong. Try again.");

function useClock() {
  const [now, setNow] = useState(() => new Date());
  useEffect(() => {
    const id = setInterval(() => setNow(new Date()), 15_000);
    return () => clearInterval(id);
  }, []);
  return now;
}

function longDate(iso: string) {
  return new Date(iso + "T00:00:00").toLocaleDateString("en-US", { weekday: "long", month: "long", day: "numeric", year: "numeric" });
}

function PinPad({ value, onChange, disabled }: { value: string; onChange: (v: string) => void; disabled?: boolean }) {
  const press = (d: string) => { if (value.length < PIN_MAX) onChange(value + d); };
  return (
    <div className="ps-pad" aria-label="PIN keypad">
      {["1", "2", "3", "4", "5", "6", "7", "8", "9"].map((d) => (
        <button key={d} type="button" disabled={disabled} onClick={() => press(d)}>{d}</button>
      ))}
      <button type="button" className="ps-pad-muted" disabled={disabled || !value} onClick={() => onChange("")}>Clear</button>
      <button type="button" disabled={disabled} onClick={() => press("0")}>0</button>
      <button type="button" className="ps-pad-muted" disabled={disabled || !value} onClick={() => onChange(value.slice(0, -1))} aria-label="Delete last digit">
        <Delete size={18} />
      </button>
    </div>
  );
}

const digitsOnly = (v: string) => v.replace(/\D/g, "").slice(0, PIN_MAX);

export function PinStationPage() {
  const station = getStation();
  const now = useClock();
  const [today, setToday] = useState<StationToday | null>(null);
  const [loadError, setLoadError] = useState("");
  const [expired, setExpired] = useState(() => (station ? stationExpired(station) : false));
  const [sectionId, setSectionId] = useState<number | null>(null);
  const [faculty, setFaculty] = useState<StationFaculty[]>([]);
  const [facultyId, setFacultyId] = useState("");
  const [pin, setPin] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [success, setSuccess] = useState("");
  const [changeOpen, setChangeOpen] = useState(false);
  const [unlockOpen, setUnlockOpen] = useState(false);

  const load = useCallback(async () => {
    if (!getStation()) return;
    try {
      const data = await getStationToday();
      setToday(data);
      setLoadError("");
    } catch (e) {
      if (e instanceof ApiError && (e.status === 401 || e.status === 403)) setExpired(true);
      else setLoadError(message(e));
    }
  }, []);

  useEffect(() => {
    if (expired) return;
    load();
    const id = setInterval(load, 60_000);
    return () => clearInterval(id);
  }, [load, expired]);

  // The station token expires at the end of the school day.
  useEffect(() => {
    if (station && !expired && stationExpired(station)) setExpired(true);
  }, [now, station, expired]);

  const selected = useMemo(() => today?.classes.find((c) => c.sectionId === sectionId) ?? null, [today, sectionId]);

  // Pick the first class still waiting for its faculty when the list loads.
  useEffect(() => {
    if (!today || (sectionId !== null && today.classes.some((c) => c.sectionId === sectionId))) return;
    setSectionId(today.classes.find((c) => c.status === "Pending")?.sectionId ?? today.classes[0]?.sectionId ?? null);
  }, [today, sectionId]);

  useEffect(() => {
    setFaculty([]); setFacultyId(""); setPin(""); setError("");
    if (sectionId === null || expired) return;
    let cancelled = false;
    getStationFaculty(sectionId)
      .then((list) => { if (!cancelled) { setFaculty(list); setFacultyId(list.find((f) => f.isAssigned)?.id ?? ""); } })
      .catch((e) => { if (!cancelled) setError(message(e)); });
    return () => { cancelled = true; };
  }, [sectionId, expired]);

  useEffect(() => {
    if (!success) return;
    const id = setTimeout(() => setSuccess(""), 8_000);
    return () => clearTimeout(id);
  }, [success]);

  if (!station) return <Navigate to="/" replace />;

  const canConfirm = !!selected && selected.status === "Pending" && !!facultyId && pin.length >= 4 && !busy && !expired;

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (!canConfirm || !selected) return;
    setBusy(true); setError("");
    try {
      const res = await stationConfirm(selected.sectionId, facultyId, pin);
      setSuccess(`${res.confirmedBy ?? "Faculty"} confirmed ${selected.subjectCode} (${selected.sectionCode}). Thank you!`);
      setPin("");
      await load();
    } catch (err) {
      setError(message(err));
      setPin("");
    } finally {
      setBusy(false);
    }
  };

  const lab = today?.lab ?? station;

  return (
    <div className="ps-root">
      <header className="ps-header">
        <div className="ps-brand">
          <img src="/img/um-form-logo.png" alt="" />
          <div>
            <h1>Faculty PIN Confirmation</h1>
            <p>{lab.name} · {lab.roomCode}</p>
          </div>
        </div>
        <div className="ps-header-right">
          <div className="ps-clock">
            <strong>{now.toLocaleTimeString("en-US", { hour: "numeric", minute: "2-digit" })}</strong>
            <span>{today ? longDate(today.date) : now.toLocaleDateString("en-US", { weekday: "long", month: "long", day: "numeric" })}</span>
          </div>
          <button type="button" className="ps-unlock" onClick={() => setUnlockOpen(true)}>
            <Lock size={15} /> Staff unlock
          </button>
        </div>
      </header>

      {expired ? (
        <main className="ps-main ps-center">
          <div className="ps-notice">
            <Clock size={28} />
            <h2>This PIN session has ended</h2>
            <p>Laboratory staff, sign in with "Staff unlock" to return to the dashboard and lock it again.</p>
          </div>
        </main>
      ) : (
        <main className="ps-main">
          <section className="ps-classes" aria-label="Today's classes">
            <div className="ps-section-title">
              <h2>Today's classes</h2>
              <button type="button" className="ps-icon-btn" onClick={load} aria-label="Refresh classes"><RefreshCw size={15} /></button>
            </div>
            {loadError && <p className="ps-error">{loadError}</p>}
            {!today && !loadError && <p className="ps-muted">Loading…</p>}
            {today && today.classes.length === 0 && (
              <p className="ps-muted">No classes are scheduled in {lab.roomCode} today.</p>
            )}
            <ul>
              {today?.classes.map((c) => (
                <li key={c.sectionId}>
                  <button
                    type="button"
                    className={`ps-class${c.sectionId === sectionId ? " is-selected" : ""}${c.status !== "Pending" ? " is-done" : ""}`}
                    onClick={() => { setSectionId(c.sectionId); setSuccess(""); }}
                  >
                    <span className="ps-class-top">
                      <b>{c.subjectCode}</b>
                      <span>Code {c.sectionCode}</span>
                      <StatusChip c={c} />
                    </span>
                    <span className="ps-class-title">{c.subjectTitle}</span>
                    <span className="ps-class-meta">
                      {c.times.join(", ")}
                      {c.kinds.filter((k) => k !== "Regular").map((k) => <em key={k}>{k}</em>)}
                    </span>
                    <span className="ps-class-meta">{c.faculty ?? "No faculty assigned"}</span>
                  </button>
                </li>
              ))}
            </ul>
          </section>

          <section className="ps-panel" aria-label="Confirm with PIN">
            {success && (
              <div className="ps-success" role="status"><CheckCircle2 size={20} /> {success}</div>
            )}
            {!selected ? (
              <p className="ps-muted">Choose your class on the left.</p>
            ) : (
              <>
                <div className="ps-selected">
                  <h2>{selected.subjectCode} · {selected.subjectTitle}</h2>
                  <p>Code {selected.sectionCode} · {selected.times.join(", ")}</p>
                  <p className="ps-present"><Users size={15} /> {selected.present} of {selected.enrolled} students logged in today</p>
                </div>

                {selected.status !== "Pending" ? (
                  <div className="ps-done">
                    <CheckCircle2 size={22} />
                    <div>
                      <b>Already confirmed{selected.confirmedBy ? ` by ${selected.confirmedBy}` : ""}.</b>
                      <span>{selected.status === "Final" ? "Laboratory staff have also given the final confirmation." : "Laboratory staff will give the final confirmation."}</span>
                    </div>
                  </div>
                ) : (
                  <form onSubmit={submit} className="ps-form">
                    <label>
                      <span>Faculty</span>
                      <select value={facultyId} onChange={(e) => { setFacultyId(e.target.value); setError(""); }} disabled={busy}>
                        <option value="">Select your name</option>
                        {faculty.map((f) => (
                          <option key={f.id} value={f.id}>{f.fullName}{f.isAssigned ? " (assigned)" : ""}</option>
                        ))}
                      </select>
                    </label>
                    <label>
                      <span>PIN</span>
                      <input
                        type="password" inputMode="numeric" autoComplete="off" maxLength={PIN_MAX}
                        value={pin} onChange={(e) => { setPin(digitsOnly(e.target.value)); setError(""); }}
                        placeholder="4 to 6 digits" disabled={busy}
                      />
                    </label>
                    <PinPad value={pin} onChange={(v) => { setPin(v); setError(""); }} disabled={busy} />
                    {error && <p className="ps-error" role="alert">{error}</p>}
                    <button type="submit" className="ps-primary" disabled={!canConfirm}>
                      {busy ? "Confirming…" : "Confirm class"}
                    </button>
                    <p className="ps-hint">
                      Substituting? Pick your own name; LabTrack records who confirmed.
                    </p>
                  </form>
                )}
              </>
            )}
            <button type="button" className="ps-link" onClick={() => setChangeOpen(true)}>
              <KeyRound size={14} /> Change my PIN
            </button>
          </section>
        </main>
      )}

      <ChangePinDialog open={changeOpen} onOpenChange={setChangeOpen} sectionId={sectionId} />
      <UnlockDialog open={unlockOpen} onOpenChange={setUnlockOpen} roomCode={lab.roomCode} />
    </div>
  );
}

function StatusChip({ c }: { c: StationClass }) {
  if (c.status === "Pending") return <span className="ps-chip">Waiting for PIN</span>;
  return <span className="ps-chip is-done">{c.status === "Final" ? "Final" : "Confirmed"}</span>;
}

function ChangePinDialog({ open, onOpenChange, sectionId }: { open: boolean; onOpenChange: (o: boolean) => void; sectionId: number | null }) {
  const [faculty, setFaculty] = useState<StationFaculty[]>([]);
  const [facultyId, setFacultyId] = useState("");
  const [current, setCurrent] = useState("");
  const [next, setNext] = useState("");
  const [again, setAgain] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [done, setDone] = useState(false);

  useEffect(() => {
    if (!open) return;
    setCurrent(""); setNext(""); setAgain(""); setError(""); setDone(false); setFacultyId("");
    getStationFaculty(sectionId ?? 0).then(setFaculty).catch((e) => setError(message(e)));
  }, [open, sectionId]);

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (next.length < 4) { setError("The new PIN must be 4 to 6 digits."); return; }
    if (next !== again) { setError("The new PINs don't match."); return; }
    setBusy(true); setError("");
    try {
      await stationChangePin(facultyId, current, next);
      setDone(true);
    } catch (err) {
      setError(message(err));
    } finally {
      setBusy(false);
    }
  };

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="ps-dialog">
        <DialogHeader>
          <DialogTitle>Change my PIN</DialogTitle>
          <DialogDescription>Enter your current PIN, then the new one twice. Forgot your PIN? Ask the administrator to reset it.</DialogDescription>
        </DialogHeader>
        {done ? (
          <div className="ps-success"><CheckCircle2 size={20} /> Your PIN was changed. Use the new one from now on.</div>
        ) : (
          <form onSubmit={submit} className="ps-form">
            <label>
              <span>Faculty</span>
              <select value={facultyId} onChange={(e) => setFacultyId(e.target.value)} disabled={busy}>
                <option value="">Select your name</option>
                {faculty.map((f) => <option key={f.id} value={f.id}>{f.fullName}</option>)}
              </select>
            </label>
            <label>
              <span>Current PIN</span>
              <input type="password" inputMode="numeric" autoComplete="off" value={current} onChange={(e) => setCurrent(digitsOnly(e.target.value))} disabled={busy} />
            </label>
            <label>
              <span>New PIN (4 to 6 digits)</span>
              <input type="password" inputMode="numeric" autoComplete="off" value={next} onChange={(e) => setNext(digitsOnly(e.target.value))} disabled={busy} />
            </label>
            <label>
              <span>New PIN again</span>
              <input type="password" inputMode="numeric" autoComplete="off" value={again} onChange={(e) => setAgain(digitsOnly(e.target.value))} disabled={busy} />
            </label>
            {error && <p className="ps-error" role="alert">{error}</p>}
            <button type="submit" className="ps-primary" disabled={busy || !facultyId || current.length < 4 || !next || !again}>
              {busy ? "Saving…" : "Change PIN"}
            </button>
          </form>
        )}
      </DialogContent>
    </Dialog>
  );
}

function UnlockDialog({ open, onOpenChange, roomCode }: { open: boolean; onOpenChange: (o: boolean) => void; roomCode: string }) {
  const [identifier, setIdentifier] = useState("");
  const [password, setPassword] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");

  useEffect(() => {
    if (open) { setIdentifier(""); setPassword(""); setError(""); }
  }, [open]);

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    setBusy(true); setError("");
    try {
      await unlockStation(identifier.trim(), password);
      // A full reload restores the staff session from the new token.
      window.location.replace("/confirm-session");
    } catch (err) {
      setError(message(err));
      setPassword("");
      setBusy(false);
    }
  };

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="ps-dialog">
        <DialogHeader>
          <DialogTitle>Staff unlock</DialogTitle>
          <DialogDescription>Laboratory staff only. Sign in to leave Faculty PIN mode in {roomCode}.</DialogDescription>
        </DialogHeader>
        <form onSubmit={submit} className="ps-form">
          <label>
            <span>School ID or email</span>
            <input value={identifier} onChange={(e) => setIdentifier(e.target.value)} autoComplete="off" disabled={busy} />
          </label>
          <label>
            <span>Password</span>
            <input type="password" value={password} onChange={(e) => setPassword(e.target.value)} autoComplete="off" disabled={busy} />
          </label>
          {error && <p className="ps-error" role="alert">{error}</p>}
          <button type="submit" className="ps-primary" disabled={busy || !identifier.trim() || !password}>
            {busy ? "Unlocking…" : "Unlock"}
          </button>
        </form>
      </DialogContent>
    </Dialog>
  );
}
