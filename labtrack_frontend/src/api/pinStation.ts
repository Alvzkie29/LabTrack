/**
 * Faculty PIN mode for the Master PC. Locking swaps the staff session for a station token that
 * the server only accepts on /api/pinstation, so a faculty member at the locked screen cannot
 * reach anything else. Staff unlock with their own username and password.
 *
 * Every call here keeps the station token on a 401: a wrong PIN or wrong staff password answers
 * 401, and that must not drop the computer out of PIN mode.
 */
import { apiRequest, setToken } from "./client";
import type { AuthResponse } from "./auth";

const STATION_KEY = "labtrack_pin_station";

export interface StationLab {
  labId: number;
  name: string;
  roomCode: string;
}

export interface StationInfo extends StationLab {
  expiresAt: string;
}

export interface StationClass {
  sectionId: number;
  sectionCode: string;
  subjectCode: string;
  subjectTitle: string;
  faculty: string | null;
  times: string[];
  kinds: string[];
  present: number;
  enrolled: number;
  status: "Pending" | "FacultyConfirmed" | "Final";
  confirmedBy: string | null;
  confirmedAt: string | null;
}

export interface StationToday {
  lab: StationLab;
  date: string;
  classes: StationClass[];
}

export interface StationFaculty {
  id: string;
  fullName: string;
  schoolId: string;
  isAssigned: boolean;
}

/** The locked station on this computer, if it is in Faculty PIN mode. */
export function getStation(): StationInfo | null {
  try {
    const raw = localStorage.getItem(STATION_KEY);
    return raw ? (JSON.parse(raw) as StationInfo) : null;
  } catch {
    return null;
  }
}

export const isStationLocked = () => getStation() !== null;
export const stationExpired = (s: StationInfo) => new Date(s.expiresAt).getTime() <= Date.now();

/** Staff lock this computer for one laboratory. The staff session is replaced by the station token. */
export async function lockStation(labId: number): Promise<StationInfo> {
  const res = await apiRequest<{ token: string; expiresAt: string; lab: StationLab }>("/api/pinstation/lock", {
    method: "POST",
    body: { labId },
  });
  const info: StationInfo = { ...res.lab, expiresAt: res.expiresAt };
  localStorage.setItem(STATION_KEY, JSON.stringify(info));
  setToken(res.token);
  return info;
}

/** Staff leave PIN mode; the returned staff session replaces the station token. */
export async function unlockStation(identifier: string, password: string): Promise<AuthResponse> {
  const res = await apiRequest<AuthResponse>("/api/pinstation/unlock", {
    method: "POST",
    body: { identifier, password },
    keepSessionOn401: true,
  });
  localStorage.removeItem(STATION_KEY);
  setToken(res.token);
  return res;
}

export const getStationToday = () =>
  apiRequest<StationToday>("/api/pinstation/today", { keepSessionOn401: true });

export const getStationFaculty = (sectionId: number) =>
  apiRequest<StationFaculty[]>(`/api/pinstation/faculty?sectionId=${sectionId}`, { keepSessionOn401: true });

export const stationConfirm = (sectionId: number, facultyId: string, pin: string) =>
  apiRequest<{ confirmationId: number; confirmedBy: string | null; facultyConfirmedAt: string }>("/api/pinstation/confirm", {
    method: "POST",
    body: { sectionId, facultyId, pin },
    keepSessionOn401: true,
  });

export const stationChangePin = (facultyId: string, currentPin: string, newPin: string) =>
  apiRequest<void>("/api/pinstation/change-pin", {
    method: "POST",
    body: { facultyId, currentPin, newPin },
    keepSessionOn401: true,
  });
