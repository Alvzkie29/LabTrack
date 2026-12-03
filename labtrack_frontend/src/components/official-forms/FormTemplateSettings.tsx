import { useEffect, useRef, useState } from "react";
import { AlertTriangle, ChevronDown, Download, FileSpreadsheet, Loader2, RotateCcw, Upload } from "lucide-react";
import { getUploadedFormTemplate, resetFormTemplate, uploadFormTemplate, type FormTemplateKind } from "@/api/reportTemplates";
import { checkFormTemplate, FORM_SPECS, formTemplate } from "@/utils/officialForms/forms";
import { saveXlsx } from "@/utils/officialForms/pagedWorkbook";
import { snackbar } from "@/utils/snackbar";

/**
 * Template settings for one Academic Affairs form: download the template in use, upload the office's
 * own (checked in the browser first), or go back to the built-in default. Only the Custodian and
 * Administrator may change it; others can download it.
 */
export function FormTemplateSettings({ kind, canEdit, disabled, onBusyChange }: {
  kind: FormTemplateKind; canEdit: boolean; disabled: boolean; onBusyChange: (busy: boolean) => void;
}) {
  const spec = FORM_SPECS[kind];
  const [uploaded, setUploaded] = useState<boolean | null>(null);
  const [loading, setLoading] = useState(true);
  const [stateError, setStateError] = useState<string | null>(null);
  const [validationError, setValidationError] = useState<string | null>(null);
  const [busy, setBusy] = useState<"download" | "upload" | "reset" | null>(null);
  const lock = useRef(false);
  const fileInput = useRef<HTMLInputElement>(null);

  async function refresh() {
    setLoading(true); setStateError(null);
    try { setUploaded((await getUploadedFormTemplate(kind)) !== null); }
    catch (e) { setUploaded(null); setStateError(e instanceof Error ? e.message : "Could not load template status."); }
    finally { setLoading(false); }
  }
  // eslint-disable-next-line react-hooks/exhaustive-deps
  useEffect(() => { setValidationError(null); void refresh(); }, [kind]);

  function start(which: "download" | "upload" | "reset") {
    if (disabled || lock.current) return false;
    lock.current = true; setBusy(which); onBusyChange(true);
    if (which === "upload") setValidationError(null);
    return true;
  }
  function finish() { lock.current = false; setBusy(null); onBusyChange(false); }

  async function download() {
    if (!start("download")) return;
    try {
      const t = await formTemplate(kind);
      saveXlsx(t.data, `${spec.code} ${spec.title} template${t.uploaded ? "" : " (default)"}.xlsx`);
      snackbar.success("Excel template is ready to download.");
    } catch (e) { snackbar.error(e instanceof Error ? e.message : "Could not download the template."); }
    finally { finish(); }
  }

  async function upload(file: File) {
    if (!start("upload")) return;
    let validated = false;
    try {
      if (file.size > 5 * 1024 * 1024) throw new Error("The file is larger than 5 MB.");
      const problems = await checkFormTemplate(kind, await file.arrayBuffer());
      if (problems.length > 0) throw new Error(`This template can't be used: ${problems.join(" ")}`);
      validated = true;
      await uploadFormTemplate(kind, file);
      snackbar.success("Template saved. Downloads now use it.");
      await refresh();
    } catch (e) {
      const text = e instanceof Error ? e.message : "Could not upload the template.";
      if (validated) snackbar.error(text); else setValidationError(text);
    } finally { finish(); if (fileInput.current) fileInput.current.value = ""; }
  }

  async function reset() {
    if (!start("reset")) return;
    try { await resetFormTemplate(kind); snackbar.success("Back to the built-in template."); await refresh(); }
    catch (e) { snackbar.error(e instanceof Error ? e.message : "Could not reset the template."); }
    finally { finish(); }
  }

  const source = busy === "upload" ? "Checking template…" : busy === "reset" ? "Restoring default…" : loading ? "Loading template…"
    : uploaded === null ? "Template status unavailable" : uploaded ? "Office-uploaded template" : "Built-in template";

  return <details className="wr-template-settings no-print">
    <summary>
      <span><FileSpreadsheet size={16} /><strong>{spec.title} template ({spec.code})</strong></span>
      <span className="wr-template-source">{source}<ChevronDown size={14} /></span>
    </summary>
    <div className="wr-template-body">
      <div>
        <p>Downloads fill this Excel template. To use a revised form, download the template, edit the first sheet in Excel (keep the {"{{placeholders}}"} listed on its "Template notes" sheet), and upload it here.</p>
        <span>.xlsx workbook · up to 5 MB · the first sheet is the form · {`{{${spec.slot}}}`} marks each line</span>
      </div>
      <div className="wr-template-actions">
        <button type="button" className="wr-secondary" disabled={disabled || !!busy} onClick={() => void download()}>
          {busy === "download" ? <Loader2 size={14} className="wr-spin" /> : <Download size={14} />}Download Template</button>
        {canEdit && <button type="button" className="wr-secondary" disabled={disabled || !!busy} onClick={() => fileInput.current?.click()}>
          {busy === "upload" ? <Loader2 size={14} className="wr-spin" /> : <Upload size={14} />}Upload Template</button>}
        {canEdit && uploaded && <button type="button" className="wr-template-reset" disabled={disabled || !!busy} onClick={() => void reset()}>
          <RotateCcw size={13} />Use the built-in template</button>}
        <input ref={fileInput} type="file" accept=".xlsx" aria-label={`Upload ${spec.title} Excel template`} className="hidden"
          onChange={e => { const file = e.target.files?.[0]; if (file) void upload(file); }} />
      </div>
      {stateError && <div className="wr-notice is-warning" role="alert">
        <AlertTriangle size={14} /><span>{stateError}</span>
        <button disabled={disabled || !!busy} onClick={() => void refresh()}>Retry template status</button>
      </div>}
      {validationError && <div className="wr-notice is-error" role="alert"><AlertTriangle size={14} /><span>{validationError}</span></div>}
    </div>
  </details>;
}
