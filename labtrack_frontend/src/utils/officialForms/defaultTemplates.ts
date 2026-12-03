/**
 * The built-in templates of the Academic Affairs Office forms, laid out after the printed forms:
 *   F-13050-206  Weekly Laboratory Utilization Report (one per faculty and class)
 *   F-13050-249  Laboratory Attendance Logsheet
 * They are made in code, so no binary file has to ship with the dashboard. "Download Template"
 * gives the office this workbook to edit in Excel and upload back. The first sheet is the form;
 * the "Template notes" sheet lists the placeholders.
 */
import type { Borders, Cell, Workbook, Worksheet } from "exceljs";
import type { ExcelJS } from "@/utils/weeklyWorkbook";

export type FormKind = "faculty-utilization" | "attendance-logsheet";

const LOGO_URL = "/img/um-form-logo.png";
const LOGO_RATIO = 797 / 290;
const GRAY = "FFD9D9D9";
const FONT = "Calibri";

const thin = { style: "thin" as const, color: { argb: "FF000000" } };
const medium = { style: "medium" as const, color: { argb: "FF000000" } };

type Opts = {
  bold?: boolean; italic?: boolean; size?: number; underline?: boolean;
  h?: "left" | "center" | "right" | "justify"; v?: "top" | "middle" | "bottom";
  wrap?: boolean; fill?: boolean; indent?: number; border?: Partial<Borders>; color?: string;
};

function put(ws: Worksheet, ref: string, value: string | null, o: Opts = {}): Cell {
  const [first, last] = ref.split(":");
  if (last) ws.mergeCells(ref);
  const cell = ws.getCell(first);
  cell.value = value;
  cell.font = { name: FONT, size: o.size ?? 10, bold: o.bold, italic: o.italic, underline: o.underline, color: o.color ? { argb: o.color } : undefined };
  cell.alignment = { horizontal: o.h ?? "left", vertical: o.v ?? "middle", wrapText: o.wrap, indent: o.indent };
  if (o.fill) cell.fill = { type: "pattern", pattern: "solid", fgColor: { argb: GRAY } };
  if (o.border) cell.border = o.border;
  return cell;
}

/** Adds borders to every cell of a range (merged cells included), keeping the ones already there. */
type Line = { style: "thin" | "medium"; color: { argb: string } };

function edge(ws: Worksheet, top: number, left: number, bottom: number, right: number, sides: { outline?: Line; inner?: Line }) {
  for (let r = top; r <= bottom; r++) for (let c = left; c <= right; c++) {
    const cell = ws.getCell(r, c);
    const b: Partial<Borders> = { ...(cell.border ?? {}) };
    if (sides.outline) {
      if (r === top) b.top = sides.outline;
      if (r === bottom) b.bottom = sides.outline;
      if (c === left) b.left = sides.outline;
      if (c === right) b.right = sides.outline;
    }
    if (sides.inner) {
      if (r > top) b.top = b.top ?? sides.inner;
      if (r < bottom) b.bottom = b.bottom ?? sides.inner;
      if (c > left) b.left = b.left ?? sides.inner;
      if (c < right) b.right = b.right ?? sides.inner;
    }
    cell.border = b;
  }
}

function underline(ws: Worksheet, row: number, from: number, to: number) {
  for (let c = from; c <= to; c++) ws.getCell(row, c).border = { ...(ws.getCell(row, c).border ?? {}), bottom: thin };
}

async function addLogo(wb: Workbook, ws: Worksheet, height: number) {
  try {
    const res = await fetch(LOGO_URL);
    if (!res.ok) return;
    const id = wb.addImage({ buffer: (await res.arrayBuffer()) as never, extension: "png" });
    ws.addImage(id, { tl: { col: 0.15, row: 0.2 }, ext: { width: Math.round(height * LOGO_RATIO), height }, editAs: "oneCell" } as never);
  } catch { /* The form still works without the letterhead picture. */ }
}

function notes(wb: Workbook, title: string, lines: [string, string][]) {
  const ws = wb.addWorksheet("Template notes");
  ws.getColumn(1).width = 26;
  ws.getColumn(2).width = 90;
  put(ws, "A1", title, { bold: true, size: 12 });
  put(ws, "A2:B2", "LabTrack fills the FIRST sheet of this workbook. Edit its layout freely (text, borders, logo, form code), keep the placeholders below where the values belong, then upload the workbook again. This sheet is not printed.", { wrap: true, v: "top" });
  ws.getRow(2).height = 45;
  put(ws, "A4", "Placeholder", { bold: true, fill: true });
  put(ws, "B4", "What LabTrack writes there", { bold: true, fill: true });
  lines.forEach(([k, v], i) => { put(ws, `A${5 + i}`, k); put(ws, `B${5 + i}`, v, { wrap: true }); });
}

// ------------------------------------------------------------------ F-13050-206

async function utilizationTemplate(Excel: ExcelJS): Promise<Workbook> {
  const wb = new Excel.Workbook();
  const ws = wb.addWorksheet("Utilization Report", {
    pageSetup: { paperSize: 9, orientation: "portrait", fitToPage: true, fitToWidth: 1, fitToHeight: 1, horizontalCentered: true,
      margins: { left: 0.5, right: 0.5, top: 0.5, bottom: 0.5, header: 0.2, footer: 0.2 } },
    views: [{ showGridLines: false }],
  });
  [14, 10, 10, 14, 10, 10, 11, 16].forEach((w, i) => { ws.getColumn(i + 1).width = w; });
  const heights: Record<number, number> = { 1: 22, 2: 20, 3: 20, 4: 6, 5: 8, 8: 8, 11: 8, 13: 20, 14: 20, 16: 10, 18: 18, 19: 18, 22: 14, 23: 24, 24: 30, 25: 18, 26: 18, 33: 10 };
  Object.entries(heights).forEach(([r, h]) => { ws.getRow(Number(r)).height = h; });

  // letterhead
  await addLogo(wb, ws, 60);
  put(ws, "C1:H1", "ACADEMIC AFFAIRS OFFICE", { bold: true, size: 16, border: { left: thin } });
  put(ws, "C2:H2", "[   ] Main     [   ] Branch ________________", { border: { left: thin } });
  put(ws, "C3:H3", "WEEKLY LABORATORY UTILIZATION REPORT", { bold: true, size: 10.5, border: { left: thin } });
  for (let c = 1; c <= 8; c++) ws.getCell(4, c).border = { bottom: medium };

  // letter
  put(ws, "G6", "Week No.:", { h: "right" });
  put(ws, "H6", "{{WeekNo}}", { h: "center" }); underline(ws, 6, 8, 8);
  put(ws, "G7", "Date:", { h: "right" });
  put(ws, "H7", "{{Date}}", { h: "center" }); underline(ws, 7, 8, 8);
  put(ws, "A9", "To:");
  put(ws, "B9:E9", "{{DepartmentHead}}", { bold: true }); underline(ws, 9, 2, 5);
  put(ws, "B10:C10", "Department Head,", { h: "right" });
  put(ws, "D10:E10", "{{Department}}"); underline(ws, 10, 4, 5);
  put(ws, "A12", "Sir/Madam:");
  put(ws, "A13:H13", "Respectfully submitting to your office the individual laboratory utilization report of", { h: "justify", indent: 8 });
  put(ws, "A14:D14", "{{FacultyName}}", { bold: true, h: "center" }); underline(ws, 14, 1, 4);
  put(ws, "E14:H14", "covering the dates as stated below.");
  put(ws, "A15:D15", "Name of Faculty", { italic: true, h: "center", size: 9 });

  // signatures
  put(ws, "A17:D17", "Prepared by:");
  put(ws, "E17:H17", "Acknowledged by:");
  put(ws, "A20:C20", "{{PreparedBy}}", { h: "center", v: "bottom", bold: true }); underline(ws, 20, 1, 3);
  underline(ws, 20, 4, 4);
  put(ws, "E20:G20", "{{FacultyName}}", { h: "center", v: "bottom", bold: true }); underline(ws, 20, 5, 7);
  underline(ws, 20, 8, 8);
  put(ws, "A21:C21", "Laboratory Custodian", { h: "center" });
  put(ws, "D21", "Date", { h: "center" });
  put(ws, "E21:G21", "Instructor", { h: "center" });
  put(ws, "H21", "Date", { h: "center" });
  for (let c = 1; c <= 8; c++) ws.getCell(16, c).border = { ...(ws.getCell(16, c).border ?? {}), bottom: thin };
  for (let r = 17; r <= 21; r++) ws.getCell(r, 5).border = { ...(ws.getCell(r, 5).border ?? {}), left: thin };
  edge(ws, 5, 1, 21, 8, { outline: thin });

  // the class
  put(ws, "A23:H23", "Laboratory:  {{Laboratory}}", { v: "top" });
  put(ws, "A24:C24", "Course:  {{Course}}", { v: "top", wrap: true });
  put(ws, "D24:F24", "Code:  {{Code}}", { v: "top", wrap: true });
  put(ws, "G24:H24", "Time:  {{Time}}", { v: "top", wrap: true });
  put(ws, "A25:C25", "REGULAR LAB SCHEDULE", { fill: true, h: "center" });
  put(ws, "D25:F25", "LABORATORY MAKE-UP", { fill: true, h: "center" });
  put(ws, "G25:H26", "TOTAL LAB HOURS", { fill: true, h: "center", bold: true });
  ["Date(s)", "# of hours", "Sub-total", "Date(s)", "# of hours", "Sub-total"].forEach((t, i) =>
    put(ws, `${"ABCDEF"[i]}26`, t, { fill: true, h: "center" }));
  for (let r = 27; r <= 32; r++) {
    ws.getRow(r).height = 22;
    put(ws, `A${r}`, "{{RegDate}}", { h: "center", v: "bottom" });
    put(ws, `B${r}`, "{{RegHours}}", { h: "center", v: "bottom" });
    put(ws, `D${r}`, "{{MakeDate}}", { h: "center", v: "bottom" });
    put(ws, `E${r}`, "{{MakeHours}}", { h: "center", v: "bottom" });
  }
  put(ws, "C27:C32", "{{RegularSubtotal}}", { h: "center", bold: true });
  put(ws, "F27:F32", "{{MakeUpSubtotal}}", { h: "center", bold: true });
  put(ws, "G27:G28", "Current:", { h: "center", bold: true });
  put(ws, "H27:H28", "{{CurrentHours}}", { h: "center" });
  put(ws, "G29:G30", "Previous:", { h: "center", bold: true });
  put(ws, "H29:H30", "{{PreviousHours}}", { h: "center" });
  put(ws, "G31:G32", "TOTAL:", { h: "center", bold: true });
  put(ws, "H31:H32", "{{TotalHours}}", { h: "center", bold: true });
  edge(ws, 23, 1, 32, 8, { outline: thin });
  edge(ws, 24, 1, 24, 8, { inner: thin, outline: thin });
  edge(ws, 25, 1, 26, 8, { inner: thin, outline: thin });
  for (let r = 27; r <= 32; r++) for (const c of [1, 2, 3, 4, 5, 6, 7, 8]) {
    const cell = ws.getCell(r, c);
    cell.border = { ...(cell.border ?? {}), left: thin, right: thin, ...(r === 32 ? { bottom: thin } : {}) };
  }

  put(ws, "A34:H36", "NOTE: This form shall be prepared in two (2) copies; one (1) copy shall be submitted to the Department Head every Monday following the week of laboratory use, while the other shall be filed by the laboratory custodian with the corresponding laboratory attendance attached.", { italic: true, bold: true, size: 9, wrap: true, h: "justify", v: "top" });
  put(ws, "A38:H38", "F-13050-206/ Rev. # 1/ Effectivity: July 23, 2021", { size: 8, bold: true, border: { top: medium } });
  for (let c = 2; c <= 8; c++) ws.getCell(38, c).border = { top: medium };

  notes(wb, "Weekly Laboratory Utilization Report (F-13050-206)", [
    ["{{RegDate}}", "REQUIRED. Marks a line of the form. Each row holding it takes one date of a regular lab meeting held that week, top to bottom. Add or remove rows to change the number of lines."],
    ["{{RegHours}}", "Hours credited for that regular meeting."],
    ["{{MakeDate}} / {{MakeHours}}", "Date and hours of a make-up class held that week, on the same lines."],
    ["{{RegularSubtotal}} / {{MakeUpSubtotal}}", "Total hours of the regular meetings / of the make-up classes this week."],
    ["{{CurrentHours}}", "REQUIRED. Hours credited this week (Monday to Saturday)."],
    ["{{PreviousHours}}", "Hours credited before this week, in this laboratory."],
    ["{{TotalHours}}", "REQUIRED. Previous + Current."],
    ["{{FacultyName}}", "REQUIRED. The faculty member's name."],
    ["{{WeekNo}}", "Week number, counted from the start of the term."],
    ["{{Date}}", "The report date chosen on the dashboard, e.g. December 7, 2026."],
    ["{{DatesCovered}}", "The week, e.g. DECEMBER 07 - 12, 2026."],
    ["{{DepartmentHead}} / {{Department}}", "The name and department typed on the dashboard."],
    ["{{PreparedBy}}", "The signed-in staff member who downloads the report."],
    ["{{Laboratory}} / {{Course}} / {{Code}} / {{Time}}", "The laboratory, subject (code and title), class code, and lab schedule."],
    ["{{SubjectCode}} / {{SubjectTitle}}", "The subject code and title on their own, if the form needs them apart."],
  ]);
  return wb;
}

// ------------------------------------------------------------------ F-13050-249

async function logsheetTemplate(Excel: ExcelJS): Promise<Workbook> {
  const wb = new Excel.Workbook();
  const ws = wb.addWorksheet("Attendance Logsheet", {
    pageSetup: { paperSize: 9, orientation: "landscape", fitToPage: true, fitToWidth: 1, fitToHeight: 1, horizontalCentered: true,
      margins: { left: 0.4, right: 0.4, top: 0.4, bottom: 0.4, header: 0.2, footer: 0.2 } },
    views: [{ showGridLines: false }],
  });
  [5, 36, 15, 15, 15, 15, 15, 15].forEach((w, i) => { ws.getColumn(i + 1).width = w; });
  [1, 2, 3].forEach((r) => { ws.getRow(r).height = 22; });
  ws.getRow(4).height = 8;
  ws.getRow(7).height = 8;
  ws.getRow(8).height = 18;
  ws.getRow(9).height = 16;

  await addLogo(wb, ws, 62);
  edge(ws, 1, 1, 3, 2, { outline: medium });
  put(ws, "C1:H1", "ACADEMIC AFFAIRS", { bold: true, size: 18, h: "center" });
  put(ws, "C2:H2", "[   ] Main     [   ] Branch ________________", { h: "center" });
  put(ws, "C3:H3", "LABORATORY ATTENDANCE LOGSHEET", { bold: true, size: 11, h: "center" });
  edge(ws, 1, 3, 3, 8, { outline: medium });

  put(ws, "A5:B5", "Laboratory:  {{Laboratory}}");
  put(ws, "C5:E5", "Subject Code:  {{SubjectCode}} ({{ClassCode}})");
  put(ws, "F5:H5", "Subject Title:  {{SubjectTitle}}");
  put(ws, "A6:B6", "Dates Covered:  {{DatesCovered}}");
  put(ws, "C6:E6", "Time:  {{Time}}");
  put(ws, "F6:H6", "Professor:  {{Professor}}");

  put(ws, "A8:B9", "Name of Student", { fill: true, h: "center", bold: true });
  for (let k = 1; k <= 6; k++) {
    const col = "CDEFGH"[k - 1];
    put(ws, `${col}8`, `Date: {{Date${k}}}`, { fill: true, size: 9 });
    put(ws, `${col}9`, "Time In", { fill: true, size: 9, h: "center" });
  }
  for (let i = 0; i < 25; i++) {
    const r = 10 + i;
    ws.getRow(r).height = 18;
    put(ws, `A${r}`, "{{No}}", { h: "right", size: 9 }).numFmt = '0"."';
    put(ws, `B${r}`, "{{StudentName}}", { size: 9 });
    for (let k = 1; k <= 6; k++) put(ws, `${"CDEFGH"[k - 1]}${r}`, `{{Time${k}}}`, { h: "center", size: 9 });
  }
  edge(ws, 8, 1, 34, 8, { outline: medium, inner: thin });

  ws.getRow(35).height = 6;
  put(ws, "A36:D36", "F-13050-249/ Rev. #1/ Effectivity: October 4, 2023", { size: 8 });
  put(ws, "E36:H36", "Page {{Page}} of {{Pages}}", { size: 8, h: "right" });

  notes(wb, "Laboratory Attendance Logsheet (F-13050-249)", [
    ["{{StudentName}}", "REQUIRED. Marks a line of the form. Each row holding it takes one student, top to bottom, as LASTNAME, Firstname M. The number of these rows is the number of students per page."],
    ["{{No}}", "The student's number on the list (1, 2, ...), continuing on later pages. The built-in form shows it as \"1.\" with the number format 0\".\"."],
    ["{{SchoolId}}", "The student's school ID, if the form has a column for it."],
    ["{{Date1}} ... {{DateN}}", "REQUIRED ({{Date1}}). The lab dates, one per column, as 12/07/26; \"(MU)\" marks a make-up class. N is the number of date columns per page."],
    ["{{Time1}} ... {{TimeN}}", "REQUIRED ({{Time1}}). The student's first PC Agent login that day, e.g. 8:02 AM; blank when the student did not log in."],
    ["{{Laboratory}}", "The class's laboratory (several are joined with \" / \")."],
    ["{{SubjectCode}} / {{ClassCode}} / {{SubjectTitle}}", "Subject code, class code and subject title."],
    ["{{Professor}} / {{Time}}", "The faculty member and the lab schedule, e.g. MW 1:00-3:00 PM."],
    ["{{DatesCovered}}", "The range chosen on the dashboard, as 11/02/26 - 11/23/26."],
    ["{{Page}} / {{Pages}}", "Page number and number of pages."],
  ]);
  return wb;
}

export async function buildDefaultTemplate(Excel: ExcelJS, kind: FormKind): Promise<ArrayBuffer> {
  const wb = kind === "faculty-utilization" ? await utilizationTemplate(Excel) : await logsheetTemplate(Excel);
  return (await wb.xlsx.writeBuffer()) as ArrayBuffer;
}
