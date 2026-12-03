import { apiRequest } from "./client";

export interface WeeklyReportRow {
  sectionId: number;
  sectionCode: string;      // the class code; the template's "SUBJECT CODE" column
  subjectCode: string;      // e.g. "CS 26"; the template's "SUBJECT TITLE" column
  subjectTitle: string;
  faculty: string | null;
  previousHours: number;    // credited before this week
  currentHours: number;     // credited this week (Monday to Saturday)
  subTotal: number;
  remarks: string; // "Completed", or each missed date with its status from Class Status; "" while the week is still running
}

export interface WeeklyReport {
  academicYear: { ayId: number; label: string; termType: string; startDate: string; endDate: string; secondTermStart: string | null };
  term: string;             // "1st Term", "2nd Term" or "Summer"; weekNumber counts from its start
  laboratory: { labId: number; name: string; roomCode: string };
  weekNumber: number;
  weekStart: string; // Monday, yyyy-mm-dd
  weekEnd: string;   // Saturday
  rows: WeeklyReportRow[];
}

export function getWeeklyReport(labId: number, ayId: number, weekStart?: string) {
  const params = new URLSearchParams({ labId: String(labId), ayId: String(ayId) });
  if (weekStart) params.set("weekStart", weekStart);
  return apiRequest<WeeklyReport>(`/api/reports/weekly?${params.toString()}`);
}

// ------------------------------------------------------------------ Weekly Laboratory Utilization Report (F-13050-206)

export interface DatedHours {
  date: string;  // yyyy-mm-dd
  hours: number;
}

export interface UtilizationClass {
  sectionId: number;
  sectionCode: string;
  subjectCode: string;
  subjectTitle: string;
  laboratory: { labId: number; name: string; roomCode: string };
  time: string;           // "MW 1:00-3:00 PM"
  regular: DatedHours[];  // regular lab meetings held this week (finally confirmed)
  makeUp: DatedHours[];   // make-up classes held this week
  regularHours: number;
  makeUpHours: number;
  currentHours: number;
  previousHours: number;  // credited before this week, in this laboratory
  totalHours: number;
}

export interface FacultyUtilization {
  academicYear: { ayId: number; label: string; termType: string };
  term: string;
  weekNumber: number;
  weekStart: string;
  weekEnd: string;
  faculty: { facultyId: string; faculty: string; classes: UtilizationClass[] }[];
}

export function getFacultyUtilization(ayId: number, weekStart: string, facultyId?: string) {
  const params = new URLSearchParams({ ayId: String(ayId), weekStart });
  if (facultyId) params.set("facultyId", facultyId);
  return apiRequest<FacultyUtilization>(`/api/reports/faculty-utilization?${params.toString()}`);
}

// ------------------------------------------------------------------ Laboratory Attendance Logsheet (F-13050-249)

export interface LogsheetStudent {
  studentId: string;
  name: string;       // "DELA CRUZ, Juan P."
  schoolId: string;
  enrolled: boolean;  // false: logged in but not on the class list
  times: Record<string, string>; // yyyy-mm-dd -> first login "HH:mm" (Philippine time)
}

export interface AttendanceLogsheet {
  sectionId: number;
  sectionCode: string;
  subjectCode: string;
  subjectTitle: string;
  professor: string | null;
  laboratory: string;
  time: string;
  from: string;
  to: string;
  dates: { date: string; makeUp: boolean }[];
  students: LogsheetStudent[];
}

export function getAttendanceLogsheet(sectionId: number, from: string, to: string) {
  const params = new URLSearchParams({ sectionId: String(sectionId), from, to });
  return apiRequest<AttendanceLogsheet>(`/api/reports/attendance-logsheet?${params.toString()}`);
}
