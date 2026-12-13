import { apiRequest } from "./client";

export interface SubjectLabHours {
  subjectId: number;
  code: string;
  title: string;
  termWeeks: number;
  requiredHours: number;
  hoursPerWeek: number;
  classesThisSemester: number;
}

export interface LabHoursSettings {
  defaultHoursPerWeek: number;
  isSaved: boolean;
  updatedAt: string | null;
  updatedBy: string | null;
  minHoursPerWeek: number;
  maxHoursPerWeek: number;
  subjects: SubjectLabHours[];
}

export interface SaveLabHours {
  password: string;
  defaultHoursPerWeek: number;
  applyDefaultToAllSubjects: boolean;
  subjects: { subjectId: number; hoursPerWeek: number }[];
}

/** Administrator and Custodian only. */
export const getLabHours = () => apiRequest<LabHoursSettings>("/api/settings/lab-hours");

/** Needs the signed-in user's password again; a wrong one answers 403 and changes nothing. */
export const saveLabHours = (body: SaveLabHours) =>
  apiRequest<{ subjectsChanged: number; classesChangedStatus: number }>("/api/settings/lab-hours", { method: "PUT", body });
