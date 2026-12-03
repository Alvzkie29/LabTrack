import { apiRequest } from "./client";

/** Numeric values, as the API binds them. */
export const ReassignmentKind = { RoomChange: 0, MakeUp: 1, VacantUse: 2 } as const;
export type ReassignmentKindValue = (typeof ReassignmentKind)[keyof typeof ReassignmentKind];
export type ReassignmentKindName = keyof typeof ReassignmentKind;

export interface LabReassignment {
  reassignmentId: number;
  kind: ReassignmentKindName;
  labId: number;
  roomCode: string;
  laboratory: string;
  date: string;      // yyyy-mm-dd
  startTime: string; // HH:mm:ss
  endTime: string;
  hours: number;
  sectionId: number | null;
  sectionCode: string | null;
  subjectCode: string | null;
  subjectTitle: string | null;
  faculty: string | null;
  releasedSectionId: number | null;
  releasedSectionCode: string | null;
  releasedSubjectCode: string | null;
  releasedFaculty: string | null;
  makeUpId: number | null;
  hasAttachment: boolean;
  reason: string | null;
  createdBy: string;
  createdAt: string;
  /** null until the class using the lab confirms; then "Awaiting final confirmation" or "Confirmed". */
  session: string | null;
}

export type SlotState = "Released" | "Moved" | "Confirmed" | "In use" | "Ended" | "Scheduled" | "No show" | "Booked";

export interface TodaySlot {
  sectionId: number | null;
  sectionCode: string | null;
  subjectCode: string | null;
  subjectTitle: string | null;
  faculty: string | null;
  startTime: string;
  endTime: string;
  /** "Regular", "Make-up", "Reassigned make-up", "Room change" or "Vacant use". */
  source: string;
  state: SlotState;
  message: string;
  canRelease: boolean;
}

export interface LabToday {
  laboratory: { labId: number; name: string; roomCode: string };
  date: string;
  now: string; // HH:mm:ss, lab time
  graceMinutes: number;
  slots: TodaySlot[];
}

export interface FacultyOption {
  id: string;
  fullName: string;
  schoolId: string;
}

export interface NewLabReassignment {
  labId: number;
  kind: ReassignmentKindValue;
  sectionId?: number;
  facultyId?: string;
  startTime: string; // HH:mm:ss
  endTime: string;
  reason?: string;
  releaseSectionId?: number;
}

export function getLabReassignments(ayId?: number) {
  return apiRequest<LabReassignment[]>(`/api/labreassignments${ayId ? `?ayId=${ayId}` : ""}`);
}

export function getLabToday(labId: number) {
  return apiRequest<LabToday>(`/api/labreassignments/today?labId=${labId}`);
}

export function getReassignmentFaculty() {
  return apiRequest<FacultyOption[]>("/api/labreassignments/faculty");
}

export function createLabReassignment(body: NewLabReassignment) {
  return apiRequest<{ reassignmentId: number; makeUpId: number | null }>("/api/labreassignments", { method: "POST", body });
}

export function deleteLabReassignment(id: number) {
  return apiRequest<void>(`/api/labreassignments/${id}`, { method: "DELETE" });
}
