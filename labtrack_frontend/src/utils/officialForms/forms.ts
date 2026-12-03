/**
 * Fills the Academic Affairs forms from LabTrack's records and downloads them as Excel workbooks.
 * Each form uses the office's uploaded template when there is one, otherwise the built-in default.
 * ExcelJS is loaded only when someone downloads, so it does not slow down the dashboard.
 */
import { getUploadedFormTemplate, type FormTemplateKind } from "@/api/reportTemplates";
import type { AttendanceLogsheet, FacultyUtilization, UtilizationClass } from "@/api/reports";
import { dateCovered, longDate, withLabSuffix } from "@/components/weekly-report/report-format";
import type { ExcelJS, Values } from "@/utils/weeklyWorkbook";
import { buildDefaultTemplate } from "./defaultTemplates";
import { buildFormWorkbook, chunk, clockTime, countNumbered, openTemplate, saveXlsx, shortDate, slotRows, type FormSheet } from "./pagedWorkbook";

interface FormSpec {
  title: string;
  code: string;
  slot: string;         // the placeholder that marks a line of the form
  required: string[];
}

export const FORM_SPECS: Record<FormTemplateKind, FormSpec> = {
  "faculty-utilization": {
    title: "Weekly Laboratory Utilization Report",
    code: "F-13050-206",
    slot: "RegDate",
    required: ["FacultyName", "CurrentHours", "TotalHours"],
  },
  "attendance-logsheet": {
    title: "Laboratory Attendance Logsheet",
    code: "F-13050-249",
    slot: "StudentName",
    required: ["Date1", "Time1"],
  },
};

const loadExcel = () => import("exceljs").then((m) => m.default as unknown as ExcelJS);
const round = (n: number) => Number(n.toFixed(2));

/** The template a form is filled from: the uploaded one, or the built-in default. */
export async function formTemplate(kind: FormTemplateKind, Excel?: ExcelJS): Promise<{ data: ArrayBuffer; uploaded: boolean }> {
  const uploaded = await getUploadedFormTemplate(kind);
  if (uploaded) return { data: uploaded, uploaded: true };
  return { data: await buildDefaultTemplate(Excel ?? await loadExcel(), kind), uploaded: false };
}

/** Problems with a template the office wants to upload, in plain words. Empty means it can be used. */
export async function checkFormTemplate(kind: FormTemplateKind, data: ArrayBuffer): Promise<string[]> {
  const spec = FORM_SPECS[kind];
  const { problems } = await openTemplate(await loadExcel(), data, spec.slot, spec.required);
  return problems;
}

async function openForFill(kind: FormTemplateKind) {
  const Excel = await loadExcel();
  const template = await formTemplate(kind, Excel);
  const spec = FORM_SPECS[kind];
  const opened = await openTemplate(Excel, template.data, spec.slot, spec.required);
  if (opened.problems.length > 0)
    throw new Error(`The ${template.uploaded ? "uploaded" : "built-in"} ${spec.title} template can't be used: ${opened.problems.join(" ")}`);
  return { Excel, ...opened, spec };
}

// ------------------------------------------------------------------ F-13050-206

export interface UtilizationOptions {
  report: FacultyUtilization;
  reportDate: string;      // yyyy-mm-dd
  departmentHead: string;
  department: string;
  preparedBy: string;
}

function utilizationPages(c: UtilizationClass, base: Values, lines: number) {
  const regular = c.regular.map((r) => ({ RegDate: shortDate(r.date), RegHours: round(r.hours) }));
  const makeUp = c.makeUp.map((m) => ({ MakeDate: shortDate(m.date), MakeHours: round(m.hours) }));
  const header: Values = {
    ...base,
    Laboratory: c.laboratory.name,
    Course: `${withLabSuffix(c.subjectCode)} - ${c.subjectTitle}`,
    SubjectCode: withLabSuffix(c.subjectCode),
    SubjectTitle: c.subjectTitle,
    Code: /^\d+$/.test(c.sectionCode) ? Number(c.sectionCode) : c.sectionCode,
    Time: c.time,
    RegularSubtotal: c.regular.length ? round(c.regularHours) : null,
    MakeUpSubtotal: c.makeUp.length ? round(c.makeUpHours) : null,
    CurrentHours: round(c.currentHours),
    PreviousHours: round(c.previousHours),
    TotalHours: round(c.totalHours),
  };
  // A week with more meetings than the form has lines continues on another page.
  const pages = Math.max(1, Math.ceil(Math.max(regular.length, makeUp.length) / lines));
  return Array.from({ length: pages }, (_, p) => ({
    header,
    lines: Array.from({ length: lines }, (_, i) => ({ ...regular[p * lines + i], ...makeUp[p * lines + i] })),
  }));
}

export async function downloadFacultyUtilization(opts: UtilizationOptions): Promise<string> {
  const { report } = opts;
  if (report.faculty.length === 0) throw new Error("No faculty member has a laboratory class in this week.");
  const { Excel, wb, ws, spec } = await openForFill("faculty-utilization");
  const lines = slotRows(ws, spec.slot).length;
  const covered = dateCovered(report.weekStart, report.weekEnd);

  const sheets: FormSheet[] = report.faculty.map((f) => {
    const base: Values = {
      WeekNo: report.weekNumber,
      Date: longDate(opts.reportDate),
      DatesCovered: covered,
      DepartmentHead: opts.departmentHead,
      Department: opts.department,
      PreparedBy: opts.preparedBy,
      FacultyName: f.faculty,
    };
    return { name: f.faculty, pages: f.classes.flatMap((c) => utilizationPages(c, base, lines)) };
  });

  const data = await buildFormWorkbook(Excel, wb, ws, spec.slot, sheets);
  const who = report.faculty.length === 1 ? report.faculty[0].faculty : "All Faculty";
  const fileName = `Utilization Report Week ${report.weekNumber} - ${who} (${covered}).xlsx`;
  saveXlsx(data, fileName);
  return fileName;
}

// ------------------------------------------------------------------ F-13050-249

/** On screen: "November 2, 2026 - November 23, 2026". */
export function logsheetRange(from: string, to: string) {
  return from === to ? longDate(from) : `${longDate(from)} - ${longDate(to)}`;
}

export async function downloadAttendanceLogsheet(sheet: AttendanceLogsheet): Promise<string> {
  const { Excel, wb, ws, spec } = await openForFill("attendance-logsheet");
  const perPage = slotRows(ws, spec.slot).length;
  const dateCols = Math.max(1, countNumbered(ws, "Date"));

  const dateChunks = chunk(sheet.dates, dateCols);
  const studentChunks = chunk(sheet.students.map((s, i) => ({ s, no: i + 1 })), perPage);
  const total = dateChunks.length * studentChunks.length;
  const base: Values = {
    Laboratory: sheet.laboratory,
    SubjectCode: withLabSuffix(sheet.subjectCode),
    ClassCode: sheet.sectionCode,
    SubjectTitle: sheet.subjectTitle,
    Professor: sheet.professor ?? "",
    Time: sheet.time,
    DatesCovered: sheet.from === sheet.to ? shortDate(sheet.from) : `${shortDate(sheet.from)} - ${shortDate(sheet.to)}`,
    Pages: total,
  };

  // Every student on each set of dates: all students for the first six dates, then for the next six.
  let page = 0;
  const pages = dateChunks.flatMap((dates) => studentChunks.map((students) => {
    page++;
    const header: Values = { ...base, Page: page };
    for (let k = 0; k < dateCols; k++) {
      const d = dates[k];
      header[`Date${k + 1}`] = d ? `${shortDate(d.date)}${d.makeUp ? " (MU)" : ""}` : null;
    }
    return {
      header,
      lines: students.map(({ s, no }) => {
        const line: Values = { No: no, StudentName: s.name, SchoolId: s.schoolId };
        dates.forEach((d, k) => { const t = s.times[d.date]; line[`Time${k + 1}`] = t ? clockTime(t) : null; });
        return line;
      }),
    };
  }));

  const data = await buildFormWorkbook(Excel, wb, ws, spec.slot, [{ name: `${sheet.sectionCode} Logsheet`, pages }]);
  const fileName = `Attendance Logsheet ${sheet.sectionCode} ${withLabSuffix(sheet.subjectCode)} (${sheet.from} to ${sheet.to}).xlsx`;
  saveXlsx(data, fileName);
  return fileName;
}
