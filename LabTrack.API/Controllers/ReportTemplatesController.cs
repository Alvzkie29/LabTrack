using System.Security.Claims;
using LabTrack.Api.Data;
using LabTrack.Api.Models;
using LabTrack.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LabTrack.Api.Controllers;

/// <summary>
/// The Excel templates the reports are filled from, one per report:
///   weekly              - the Laboratory Management Office's weekly report
///   faculty-utilization - the Weekly Laboratory Utilization Report, one per faculty (F-13050-206)
///   attendance-logsheet - the Laboratory Attendance Logsheet (F-13050-249)
/// The Custodian uploads the office's own workbook; the dashboard checks it and fills it in the
/// browser. Until one is uploaded, the dashboard uses its built-in default. The files are kept in
/// App_Data, outside wwwroot, so only signed-in staff can download them.
/// </summary>
[ApiController]
[Route("api/reporttemplates")]
[Authorize(Roles = "LabAssistant,Custodian,Administrator")]
public class ReportTemplatesController : ControllerBase
{
    private const long MaxBytes = 5 * 1024 * 1024;
    private const string XlsxType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    /// <summary>Each report's template file name. The weekly report keeps its original file name.</summary>
    private static readonly Dictionary<string, string> Files = new(StringComparer.Ordinal)
    {
        ["weekly"] = "weekly-report.xlsx",
        ["faculty-utilization"] = "faculty-utilization.xlsx",
        ["attendance-logsheet"] = "attendance-logsheet.xlsx",
    };

    private readonly ApplicationDbContext _db;
    private readonly string _folder;

    public ReportTemplatesController(ApplicationDbContext db, IWebHostEnvironment env)
    {
        _db = db;
        _folder = Path.Combine(env.ContentRootPath, "App_Data", "templates");
    }

    private string? PathOf(string kind) => Files.TryGetValue(kind, out var name) ? Path.Combine(_folder, name) : null;

    /// <summary>The uploaded template, or 404 when none has been uploaded (the dashboard then uses its default).</summary>
    [HttpGet("{kind}")]
    public IActionResult Get(string kind)
    {
        var path = PathOf(kind);
        if (path is null) return NotFound(new { message = "There is no such report template." });
        if (!System.IO.File.Exists(path)) return NotFound(new { message = "No template uploaded; the default is used." });
        var info = new FileInfo(path);
        Response.Headers["X-Template-Updated"] = info.LastWriteTimeUtc.ToString("o");
        return PhysicalFile(path, XlsxType, $"{kind}-template.xlsx");
    }

    /// <summary>Replace the template. The dashboard checks the sheets and placeholders before sending it.</summary>
    [HttpPut("{kind}")]
    [Authorize(Roles = "Custodian,Administrator")]
    [RequestSizeLimit(MaxBytes + 64 * 1024)]
    public async Task<IActionResult> Upload(string kind, IFormFile? file)
    {
        var path = PathOf(kind);
        if (path is null) return NotFound(new { message = "There is no such report template." });
        if (file is null || file.Length == 0) return BadRequest(new { message = "Choose an .xlsx file." });
        if (file.Length > MaxBytes) return BadRequest(new { message = "The file is larger than 5 MB." });
        if (!file.FileName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { message = "Only .xlsx files are accepted. In Excel, use Save As > Excel Workbook." });

        // An .xlsx is a zip file, which starts with "PK".
        await using (var check = file.OpenReadStream())
        {
            var head = new byte[2];
            if (await check.ReadAsync(head) < 2 || head[0] != (byte)'P' || head[1] != (byte)'K')
                return BadRequest(new { message = "The file is not a valid .xlsx workbook." });
        }

        Directory.CreateDirectory(_folder);
        var temp = path + ".uploading";
        await using (var output = System.IO.File.Create(temp))
        await using (var input = file.OpenReadStream())
            await input.CopyToAsync(output);
        System.IO.File.Move(temp, path, overwrite: true);

        await Audit(kind, "ReportTemplateUploaded", $"File={file.FileName}, Bytes={file.Length}");
        return Ok(new { message = "Template saved." });
    }

    /// <summary>Go back to the default template.</summary>
    [HttpDelete("{kind}")]
    [Authorize(Roles = "Custodian,Administrator")]
    public async Task<IActionResult> Reset(string kind)
    {
        var path = PathOf(kind);
        if (path is null) return NotFound(new { message = "There is no such report template." });
        if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
        await Audit(kind, "ReportTemplateReset", "Back to the default template");
        return NoContent();
    }

    private async Task Audit(string kind, string action, string details)
    {
        _db.AuditLogs.Add(new AuditLog
        {
            UserId = User.FindFirst("sub")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value,
            Action = action,
            EntityType = "ReportTemplate",
            EntityId = kind,
            Details = details,
            IpAddress = this.CallerIp(),
        });
        await _db.SaveChangesAsync();
    }
}
