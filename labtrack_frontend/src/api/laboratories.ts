import { apiRequest } from "./client";

export interface LaboratorySummary {
  labId: number;
  name: string;
  roomCode: string;
  capacity: number;
  isActive: boolean;
  /** PCs in service. */
  workstationCount: number;
  /** PCs taken out of service. */
  inactiveWorkstationCount?: number;
  /** Classes meeting in this lab in the active semester. */
  classCount?: number;
}

export interface WorkstationEntry {
  workstationId: number;
  seatLabel: string;
  pcIdentifier: string;
  isActive: boolean;
}

export interface LaboratoryInput {
  name: string;
  roomCode: string;
  capacity: number;
}

/** Active labs only (what the lab pickers on other pages offer). */
export function getLaboratories() {
  return apiRequest<LaboratorySummary[]>("/api/laboratories");
}

/** Every lab, deactivated ones included (the Laboratories page). */
export function getAllLaboratories() {
  return apiRequest<LaboratorySummary[]>("/api/laboratories?includeInactive=true");
}

/** The registered PCs of one lab (the seating list). There is no live status any more. */
export function getLabWorkstations(labId: number) {
  return apiRequest<WorkstationEntry[]>(`/api/laboratories/${labId}/workstations`);
}

/** A PC with a student logged in now: they logged in today and their class hasn't ended yet. */
export interface WorkstationInUse {
  workstationId: number;
  student: string;
  studentSchoolId: string;
  sectionCode: string;
  subjectCode: string;
  loginTime: string;   // UTC
  endsAt: string;      // "HH:mm", Philippine time
}

export function getLabInUse(labId: number) {
  return apiRequest<WorkstationInUse[]>(`/api/laboratories/${labId}/in-use`);
}

export function createLaboratory(body: LaboratoryInput) {
  return apiRequest<LaboratorySummary>("/api/laboratories", { method: "POST", body });
}

export function updateLaboratory(labId: number, body: LaboratoryInput) {
  return apiRequest<LaboratorySummary>(`/api/laboratories/${labId}`, { method: "PUT", body });
}

export function setLaboratoryActive(labId: number, on: boolean) {
  return on
    ? apiRequest<void>(`/api/laboratories/${labId}/activate`, { method: "POST" })
    : apiRequest<void>(`/api/laboratories/${labId}`, { method: "DELETE" });
}

export function addWorkstation(labId: number, pcIdentifier: string, seatLabel: string) {
  return apiRequest<WorkstationEntry>("/api/workstations", {
    method: "POST", body: { labId, pcIdentifier, seatLabel },
  });
}

/** Registers PCs prefix+from … prefix+to (e.g. CL3-PC01…CL3-PC40); existing ones are skipped. */
export function addWorkstationRange(labId: number, prefix: string, from: number, to: number) {
  return apiRequest<{ added: number; skipped: number }>(`/api/laboratories/${labId}/workstations/bulk`, {
    method: "POST", body: { prefix, from, to },
  });
}

export function updateWorkstation(workstationId: number, pcIdentifier: string, seatLabel: string) {
  return apiRequest<WorkstationEntry>(`/api/workstations/${workstationId}`, {
    method: "PUT", body: { pcIdentifier, seatLabel },
  });
}

export function setWorkstationActive(workstationId: number, on: boolean) {
  return apiRequest<void>(`/api/workstations/${workstationId}/active?on=${on}`, { method: "POST" });
}
