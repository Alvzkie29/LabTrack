/**
 * Fills a one-page paper form, kept as an Excel template, once per page.
 *
 * The template's first worksheet is one printed page of the form. Cells hold {{Key}} placeholders.
 * Rows that hold the form's "slot" placeholder (for example {{StudentName}}) are the form's lines:
 * the first slot row takes the first line of the page, the next slot row the next, and so on, so the
 * template decides how many lines a page has. Each page is copied below the previous one on the
 * same sheet with a page break between them, keeping the template's styles, merged cells, column
 * widths, print settings and pictures (the letterhead).
 */
import type { Workbook, Worksheet } from "exceljs";
import {
  copyImages, copyRow, copySheetSettings, lastUsedCol, lastUsedRow, merge, merges, rowsWith, sheetName,
  type ExcelJS, type Values,
} from "@/utils/weeklyWorkbook";

export interface FormPage {
  header: Values;   // placeholders used anywhere on the page
  lines: Values[];  // one per slot row, in order; fewer than the slot rows leaves the rest blank
}

export interface FormSheet {
  name: string;
  pages: FormPage[];
}

/** Every placeholder name used on the sheet. */
export function placeholdersOf(ws: Worksheet): Set<string> {
  const found = new Set<string>();
  ws.eachRow({ includeEmpty: false }, (row) => row.eachCell({ includeEmpty: false }, (cell) => {
    const v = cell.value;
    const text = typeof v === "string" ? v : v && typeof v === "object" && "richText" in v ? v.richText.map((t) => t.text).join("") : "";
    for (const m of text.matchAll(/\{\{(\w+)\}\}/g)) found.add(m[1]);
  }));
  return found;
}

/** The highest N used in {{PrefixN}} placeholders: how many date columns the logsheet template has. */
export function countNumbered(ws: Worksheet, prefix: string): number {
  let n = 0;
  for (const name of placeholdersOf(ws)) {
    const m = name.match(new RegExp(`^${prefix}(\\d+)$`));
    if (m) n = Math.max(n, Number(m[1]));
  }
  return n;
}

/** Slot rows: every row holding the slot placeholder, top to bottom. */
export const slotRows = (ws: Worksheet, slot: string) => rowsWith(ws, `{{${slot}}}`).sort((a, b) => a - b);

/** Opens a template and checks it, returning its form sheet or the problems in plain words. */
export async function openTemplate(Excel: ExcelJS, data: ArrayBuffer, slot: string, required: string[]):
  Promise<{ wb: Workbook; ws: Worksheet; problems: string[] }> {
  const wb = new Excel.Workbook();
  try {
    await wb.xlsx.load(data);
  } catch {
    return { wb, ws: null as never, problems: ["The file could not be opened as an Excel (.xlsx) workbook."] };
  }
  const ws = wb.worksheets[0];
  if (!ws) return { wb, ws: null as never, problems: ["The workbook has no worksheet."] };
  const problems: string[] = [];
  const names = placeholdersOf(ws);
  if (slotRows(ws, slot).length === 0) problems.push(`The first sheet has no row with {{${slot}}}, so there is nowhere to write the lines of the form.`);
  const missing = required.filter((k) => !names.has(k));
  if (missing.length > 0) problems.push(`The first sheet is missing ${missing.map((k) => `{{${k}}}`).join(", ")}.`);
  return { wb, ws, problems };
}

/** Writes the pages into a new workbook, one sheet per FormSheet, and returns the .xlsx bytes. */
export async function buildFormWorkbook(Excel: ExcelJS, tpl: Workbook, src: Worksheet, slot: string, sheets: FormSheet[]): Promise<ArrayBuffer> {
  const out = new Excel.Workbook();
  out.creator = "LabTrack";
  out.created = new Date();
  const imageIds = new Map<number, number>();

  const slots = slotRows(src, slot);
  const boxes = merges(src);
  const maxCol = lastUsedCol(src);
  // A page ends at its last row with a value, merged cell or picture, or the last formatted row.
  const pageRows = Math.max(
    lastUsedRow(src),
    src.rowCount,
    ...boxes.map((m) => m.bottom),
    ...src.getImages().map((img) => Math.ceil((img.range as unknown as { br?: { row: number } }).br?.row ?? 0)),
  );
  const usedNames = new Set<string>();

  for (const sheet of sheets) {
    let name = sheetName(sheet.name) || "Sheet";
    for (let i = 2; usedNames.has(name.toLowerCase()); i++) name = sheetName(`${sheet.name.slice(0, 27)} (${i})`);
    usedNames.add(name.toLowerCase());
    const ws = out.addWorksheet(name);
    copySheetSettings(src, ws, maxCol);

    sheet.pages.forEach((page, p) => {
      const offset = p * pageRows;
      for (let r = 1; r <= pageRows; r++) {
        const k = slots.indexOf(r);
        copyRow(src, r, ws, offset + r, maxCol, k >= 0 ? { ...page.header, ...(page.lines[k] ?? {}) } : page.header);
      }
      for (const m of boxes) merge(ws, m.top + offset, m.left, m.bottom + offset, m.right);
      copyImages(tpl, src, out, ws, imageIds, 0, offset);
      if (p < sheet.pages.length - 1) ws.getRow(offset + pageRows).addPageBreak();
    });

    // Several pages on one sheet: each form page on its own sheet of paper. A template that fits its
    // page to one sheet now fits the whole sheet to one page wide and as many tall as there are pages,
    // which, with the page breaks between them, prints every page at the template's own scale.
    if (sheet.pages.length > 1) {
      const setup = ws.pageSetup as unknown as Record<string, unknown>;
      delete setup.printArea;
      if (setup.fitToPage) { setup.fitToWidth = 1; setup.fitToHeight = sheet.pages.length; }
    }
  }
  return (await out.xlsx.writeBuffer()) as ArrayBuffer;
}

/** "2026-12-07" to "12/07/26", as the office writes dates on its forms. */
export function shortDate(iso: string): string {
  const [y, m, d] = iso.slice(0, 10).split("-");
  return `${m}/${d}/${y.slice(2)}`;
}

/** "13:05" to "1:05 PM". */
export function clockTime(hhmm: string): string {
  const [h, m] = hhmm.split(":").map(Number);
  return `${((h + 11) % 12) + 1}:${String(m).padStart(2, "0")} ${h < 12 ? "AM" : "PM"}`;
}

export function saveXlsx(data: ArrayBuffer, fileName: string) {
  const url = URL.createObjectURL(new Blob([data], { type: "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" }));
  const a = document.createElement("a");
  a.href = url;
  a.download = fileName.replace(/[\\/:*?"<>|]/g, "-");
  document.body.appendChild(a);
  a.click();
  a.remove();
  setTimeout(() => URL.revokeObjectURL(url), 10_000);
}

/** Splits a list into chunks of `size`; an empty list still gives one empty chunk (one blank page). */
export function chunk<T>(list: T[], size: number): T[][] {
  if (list.length === 0) return [[]];
  const out: T[][] = [];
  for (let i = 0; i < list.length; i += size) out.push(list.slice(i, i + size));
  return out;
}
