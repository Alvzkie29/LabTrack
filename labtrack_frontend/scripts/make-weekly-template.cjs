// Builds public/templates/labmo-weekly-template.xlsx from the Laboratory Management Office's own
// weekly workbook (its "CL3-Wn" and "Wn" sheets), keeping the letterhead, fonts, fills, borders and
// widths, and putting LabTrack's {{placeholders}} in the data rows. Run once:
//   node scripts/make-weekly-template.cjs   (from labtrack_frontend) "<office workbook>.xlsx" CL3-W8 W8
const ExcelJS = require("exceljs");
const [, , source, clName = "CL3-W8", wName = "W8"] = process.argv;

const STATUSES = ["On-site", "No Teacher Around", "No Students and Teacher Around", "Fieldwork", "Research Subject/OJT",
  "On Leave", "Others", "Holiday", "Class Suspension", "Departmental Exam", "Term Break", "Intramurals"];

const clone = (v) => (v === undefined ? v : JSON.parse(JSON.stringify(v)));
const plain = (v) => (v && typeof v === "object" && ("formula" in v || "sharedFormula" in v) ? (v.result ?? null) : v);

function copyRow(src, sr, dst, dr, maxCol, values = {}) {
  const s = src.getRow(sr), d = dst.getRow(dr);
  if (s.height) d.height = s.height;
  for (let c = 1; c <= maxCol; c++) {
    const sc = s.getCell(c), dc = d.getCell(c);
    dc.style = clone(sc.style);
    const slave = sc.isMerged && sc.master.address !== sc.address;
    dc.value = c in values ? values[c] : slave ? null : plain(sc.value);
  }
}
function mergesOf(ws) {
  return (ws.model.merges || []).map((m) => {
    const [a, b] = m.split(":");
    const p = (r) => { const x = r.match(/^([A-Z]+)(\d+)$/); return { c: x[1].split("").reduce((n, ch) => n * 26 + ch.charCodeAt(0) - 64, 0), r: +x[2] }; };
    const s = p(a), e = p(b || a);
    return { top: s.r, left: s.c, bottom: e.r, right: e.c };
  });
}
function settings(src, dst, maxCol) {
  for (let c = 1; c <= maxCol; c++) if (src.getColumn(c).width) dst.getColumn(c).width = src.getColumn(c).width;
  dst.pageSetup = { ...clone(src.pageSetup) };
  dst.views = clone(src.views);
}

(async () => {
  const wb = new ExcelJS.Workbook();
  await wb.xlsx.readFile(source);
  const out = new ExcelJS.Workbook();
  out.creator = "LabTrack";

  // ---------------- CL: the weekly report of one laboratory
  const cl = wb.getWorksheet(clName);
  const CL = out.addWorksheet("CL");
  settings(cl, CL, 8);
  const dataRow = 19;
  // the footer starts after the last class row: the first row below the data with "Prepared by:" above it
  let footerFrom = dataRow + 1;
  cl.eachRow((row, r) => { if (row.getCell(1).value === "Prepared by:") footerFrom = r - 1; });
  for (let r = 1; r < dataRow; r++) copyRow(cl, r, CL, r, 8);
  CL.getCell("A10").value = "{{Title}}";
  CL.getCell("A12").value = "DEPARTMENT:  {{Department}}";
  CL.getCell("H12").value = "{{Date}}";
  CL.getCell("H13").value = "{{Week}}";
  CL.getCell("H14").value = "{{DateCovered}}";
  copyRow(cl, dataRow, CL, dataRow, 8, { 1: "{{Faculty}}", 2: "{{Code}}", 3: "{{Subject}}", 4: "{{Previous}}", 5: "{{Current}}", 6: "{{SubTotal}}", 7: "{{Remarks}}" });
  let r2 = dataRow + 1;
  for (let r = footerFrom; r <= footerFrom + 6; r++, r2++) copyRow(cl, r, CL, r2, 8);
  // the custodian's name under "Prepared by:"
  CL.eachRow((row) => { const v = row.getCell(1).value; if (typeof v === "string" && /BENTAYAO/i.test(v)) row.getCell(1).value = "{{PreparedBy}}"; });
  for (const m of mergesOf(cl)) {
    if (m.bottom < dataRow || (m.top === dataRow && m.bottom === dataRow)) CL.mergeCells(m.top, m.left, m.bottom, m.right);
    else if (m.top >= footerFrom) CL.mergeCells(m.top - footerFrom + dataRow + 1, m.left, m.bottom - footerFrom + dataRow + 1, m.right);
  }
  for (const img of cl.getImages()) {
    const media = wb.getImage(Number(img.imageId));
    const id = out.addImage({ buffer: media.buffer, extension: media.extension });
    const range = img.range;
    CL.addImage(id, range.br ? { tl: range.tl, br: range.br, editAs: range.editAs } : { tl: range.tl, ext: range.ext, editAs: range.editAs });
  }

  // ---------------- W: the daily monitoring sheet, one block per laboratory (CL3, CL4, CL5 colours)
  const w = wb.getWorksheet(wName);
  const W = out.addWorksheet("W");
  settings(w, W, 17);
  const starts = [];
  w.eachRow((row, r) => { const v = row.getCell(1).value; if (typeof v === "string" && /^COMPUTING LABORATORY/i.test(v)) starts.push(r); });
  const wMerges = mergesOf(w);
  let cursor = 1;
  starts.forEach((start, i) => {
    const next = starts[i + 1] ?? start + 26;
    const footer = next - 2, gap = next - 1; // a footer row and a blank row close each block
    const header = start + 2, data = start + 3;
    const map = [[start, {}], [start + 1, {}], [header, {}], [data, {}], [footer, {}], [gap, {}]];
    map[0][1] = { 1: "{{LabTitle}}" };
    map[1][1] = { 1: "{{WeekLine}}" };
    map[2][1] = { 8: "{{Day1}}", 9: "{{Day2}}", 10: "{{Day3}}", 11: "{{Day4}}", 12: "{{Day5}}" };
    map[3][1] = { 1: "{{Shift}}", 2: "{{Time}}", 3: "{{Faculty}}", 4: "{{Code}}", 5: "{{Course}}", 6: "{{Room}}", 7: "{{Students}}",
      8: "{{Day1Status}}", 9: "{{Day2Status}}", 10: "{{Day3Status}}", 11: "{{Day4Status}}", 12: "{{Day5Status}}",
      13: "{{Remarks}}", 14: "{{Current}}", 15: "{{Previous}}", 16: "{{Total}}", 17: "{{Remaining}}" };
    map.forEach(([src, values], k) => {
      copyRow(w, src, W, cursor + k, 17, values);
      for (const m of wMerges)
        if (m.top === src && m.bottom === src && src !== data) W.mergeCells(cursor + k, m.left, cursor + k, m.right);
    });
    for (let c = 8; c <= 12; c++)
      W.getCell(cursor + 3, c).dataValidation = { type: "list", allowBlank: true, formulae: [`"${STATUSES.join(",")}"`] };
    cursor += map.length;
  });

  // ---------------- notes
  const notes = out.addWorksheet("Template notes");
  notes.getColumn(1).width = 110;
  [
    "LabTrack weekly report template, made from the Laboratory Management Office's own workbook.",
    "Sheet CL: the weekly report of one laboratory. LabTrack copies it once per lab (CL3-W8 ...) and repeats the {{Faculty}} row once per class.",
    "Sheet W: the daily monitoring sheet. Each block starts at {{LabTitle}}; its {{Shift}} row is repeated per class, then a footer row and a blank row.",
    "Labs take the blocks' colours in turn. Change fonts, colours, widths or the letterhead freely, but keep the {{...}} markers.",
    "Upload a changed copy in the dashboard: Weekly Report > Template.",
  ].forEach((t, i) => (notes.getCell(i + 1, 1).value = t));

  await out.xlsx.writeFile("public/templates/labmo-weekly-template.xlsx");
  console.log("CL footer from row", footerFrom, "| W blocks at", starts.join(","), "| written");
})();
