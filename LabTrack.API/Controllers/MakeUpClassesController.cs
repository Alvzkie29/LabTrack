using System.Globalization;
using System.Security.Claims;
using LabTrack.Api.Data;
using LabTrack.Api.Models;
using LabTrack.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LabTrack.Api.Controllers;

public class CreateMakeUpClassForm
{
    public int SectionId { get; set; }
    public int LabId { get; set; }
    public DateOnly Date { get; set; }
    public TimeOnly StartTime { get; set; }
    public TimeOnly EndTime { get; set; }
    public string? Reason { get; set; }
    /// <summary>The approved request: a PDF or a photo (JPG or PNG), at most 5 MB.</summary>
    public IFormFile? Attachment { get; set; }
}

/// <summary>
/// Approved make-up classes. The Custodian or a Lab Assistant records the date, time, class and
/// laboratory from the approved request, and attaches the request itself as proof. From then on
/// the make-up behaves like a lab meeting on that date: the PC Agent offers the class, the
/// faculty confirms it, and its hours count once finally confirmed.
/// </summary>
[ApiController]
[Route("api/[controller]")]
[Authorize(Roles = "LabAssistant,Custodian,Administrator")]
public class MakeUpClassesController : ControllerBase
{
    private const long MaxBytes = 5 * 1024 * 1024;

    private static readonly Dictionary<string, string> AllowedTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".png"] = "image/png",
    };

    private readonly ApplicationDbContext _db;
    private readonly string _folder;

    public MakeUpClassesController(ApplicationDbContext db, IWebHostEnvironment env)
    {
        _db = db;
        _folder = Path.Combine(env.ContentRootPath, "App_Data", "makeup");
    }

    /// <summary>The make-up classes of a semester (the active one by default), newest first.</summary>
    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] int? ayId)
    {
        var semester = await ayId.OrActiveAsync(_db);
        var list = await _db.MakeUpClasses
            .Where(m => m.CourseSection.AyId == semester)
            .OrderByDescending(m => m.Date).ThenBy(m => m.StartTime)
            .Select(m => new
            {
                m.MakeUpId,
                m.SectionId,
                m.CourseSection.SectionCode,
                SubjectCode = m.CourseSection.Subject.Code,
                SubjectTitle = m.CourseSection.Subject.Title,
                Faculty = m.CourseSection.Faculty != null ? m.CourseSection.Faculty.FullName : null,
                m.LabId,
                Laboratory = m.Laboratory.Name,
                m.Laboratory.RoomCode,
                m.Date,
                m.StartTime,
                m.EndTime,
                m.Reason,
                m.AttachmentName,
                FromReassignment = _db.LabReassignments.Any(r => r.MakeUpId == m.MakeUpId),
                CreatedBy = m.CreatedByUser.FullName,
                m.CreatedAt,
            })
            .ToListAsync();

        // Whether each make-up already has a session confirmation, which locks it.
        var keys = list.Select(m => m.SectionId).Distinct().ToList();
        var confirmed = (await _db.SessionConfirmations
                .Where(c => keys.Contains(c.SectionId) && c.SessionType == SessionType.Physical)
                .Select(c => new { c.SectionId, c.SessionDate, c.FinalConfirmedAt })
                .ToListAsync())
            .GroupBy(c => (c.SectionId, DateOnly.FromDateTime(c.SessionDate)))
            .ToDictionary(g => g.Key, g => g.Any(c => c.FinalConfirmedAt != null));

        return Ok(list.Select(m => new
        {
            m.MakeUpId, m.SectionId, m.SectionCode, m.SubjectCode, m.SubjectTitle, m.Faculty,
            m.LabId, m.Laboratory, m.RoomCode, m.Date, m.StartTime, m.EndTime, m.Reason,
            m.AttachmentName, m.FromReassignment, m.CreatedBy, m.CreatedAt,
            Hours = (decimal)(m.EndTime - m.StartTime).TotalHours,
            Session = confirmed.TryGetValue((m.SectionId, m.Date), out var final)
                ? (final ? "Confirmed" : "Awaiting final confirmation")
                : null,
        }));
    }

    [HttpPost]
    [RequestSizeLimit(MaxBytes + 256 * 1024)]
    public async Task<IActionResult> Create([FromForm] CreateMakeUpClassForm form)
    {
        var section = await _db.CourseSections
            .Include(c => c.AcademicYear)
            .Include(c => c.Subject)
            .FirstOrDefaultAsync(c => c.SectionId == form.SectionId);
        if (section is null) return BadRequest(new { message = "Choose a class." });

        var lab = await _db.Laboratories.FindAsync(form.LabId);
        if (lab is null) return BadRequest(new { message = "Choose a laboratory." });

        if (form.EndTime <= form.StartTime)
            return BadRequest(new { message = "The end time must be later than the start time." });

        var problem = await LabBookings.MakeUpDateProblemAsync(_db, section, form.Date)
                      ?? await LabBookings.LabClashAsync(_db, lab, section.AyId, form.Date, form.StartTime, form.EndTime);
        if (problem is not null) return StatusCode(problem.Status, new { message = problem.Message });

        // The approved request.
        var (stored, contentType, error) = await SaveAttachmentAsync(form.Attachment);
        if (error is not null) return BadRequest(new { message = error });
        var file = form.Attachment!;

        var userId = UserId();
        var makeUp = new MakeUpClass
        {
            SectionId = section.SectionId,
            LabId = lab.LabId,
            Date = form.Date,
            StartTime = form.StartTime,
            EndTime = form.EndTime,
            Reason = string.IsNullOrWhiteSpace(form.Reason) ? null : form.Reason.Trim()[..Math.Min(300, form.Reason.Trim().Length)],
            AttachmentName = Path.GetFileName(file.FileName)[..Math.Min(200, Path.GetFileName(file.FileName).Length)],
            AttachmentStoredName = stored!,
            AttachmentContentType = contentType!,
            CreatedBy = userId!,
        };
        _db.MakeUpClasses.Add(makeUp);
        try
        {
            await _db.SaveChangesAsync();
        }
        catch
        {
            DeleteStoredFile(stored!);
            throw;
        }

        await AuditAsync("MakeUpClassCreated", makeUp,
            $"SectionId={section.SectionId} ({section.SectionCode}), Lab={lab.RoomCode}, Date={form.Date:yyyy-MM-dd}, {form.StartTime:HH:mm}-{form.EndTime:HH:mm}");
        return Ok(new { makeUp.MakeUpId });
    }

    /// <summary>The approved request that was attached.</summary>
    [HttpGet("{id:int}/attachment")]
    public async Task<IActionResult> Attachment(int id)
    {
        var m = await _db.MakeUpClasses.FindAsync(id);
        if (m is null) return NotFound();
        if (m.AttachmentStoredName.Length == 0) return NotFound(new { message = "No approved request has been attached yet." });
        var path = Path.Combine(_folder, m.AttachmentStoredName);
        if (!System.IO.File.Exists(path)) return NotFound(new { message = "The attachment file is missing." });
        return PhysicalFile(path, m.AttachmentContentType, m.AttachmentName);
    }

    /// <summary>Removes a make-up class that was entered by mistake. Not allowed once its session was confirmed.</summary>
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id)
    {
        var m = await _db.MakeUpClasses.Include(x => x.CourseSection).FirstOrDefaultAsync(x => x.MakeUpId == id);
        if (m is null) return NotFound();
        if (await _db.LabReassignments.AnyAsync(r => r.MakeUpId == id))
            return Conflict(new { message = "This make-up class was recorded as a lab reassignment. Remove it from Lab Reassignments instead." });

        var date = m.Date.ToDateTime(TimeOnly.MinValue);
        if (await _db.SessionConfirmations.AnyAsync(c => c.SectionId == m.SectionId && c.SessionDate == date && c.SessionType == SessionType.Physical))
            return Conflict(new { message = "This make-up class already has a session confirmation, so it can't be removed." });

        _db.MakeUpClasses.Remove(m);
        await _db.SaveChangesAsync();
        DeleteStoredFile(m.AttachmentStoredName);

        await AuditAsync("MakeUpClassDeleted", m,
            $"SectionId={m.SectionId} ({m.CourseSection.SectionCode}), Date={m.Date:yyyy-MM-dd}, {m.StartTime:HH:mm}-{m.EndTime:HH:mm}");
        return NoContent();
    }

    /// <summary>
    /// Attaches (or replaces) the approved request. A make-up recorded on the spot as a lab
    /// reassignment starts without one, and gets it here once the request is approved.
    /// </summary>
    [HttpPost("{id:int}/attachment")]
    [RequestSizeLimit(MaxBytes + 256 * 1024)]
    public async Task<IActionResult> UploadAttachment(int id, IFormFile? attachment)
    {
        var m = await _db.MakeUpClasses.FindAsync(id);
        if (m is null) return NotFound();

        var (stored, contentType, error) = await SaveAttachmentAsync(attachment);
        if (error is not null) return BadRequest(new { message = error });

        var previous = m.AttachmentStoredName;
        m.AttachmentName = Path.GetFileName(attachment!.FileName)[..Math.Min(200, Path.GetFileName(attachment.FileName).Length)];
        m.AttachmentStoredName = stored!;
        m.AttachmentContentType = contentType!;
        try
        {
            await _db.SaveChangesAsync();
        }
        catch
        {
            DeleteStoredFile(stored!);
            throw;
        }
        DeleteStoredFile(previous);

        await AuditAsync("MakeUpClassAttachmentAdded", m, $"MakeUpId={m.MakeUpId}, File={m.AttachmentName}");
        return Ok(new { m.MakeUpId, m.AttachmentName });
    }

    /// <summary>Checks and stores an approved request. Returns the stored name and content type, or an error for staff.</summary>
    private async Task<(string? Stored, string? ContentType, string? Error)> SaveAttachmentAsync(IFormFile? file)
    {
        if (file is null || file.Length == 0) return (null, null, "Attach the approved request (PDF, JPG or PNG).");
        if (file.Length > MaxBytes) return (null, null, "The attachment is larger than 5 MB.");
        var ext = Path.GetExtension(file.FileName);
        if (!AllowedTypes.TryGetValue(ext, out var contentType))
            return (null, null, "The attachment must be a PDF, JPG or PNG file.");
        if (!await LooksLikeAsync(file, ext))
            return (null, null, "The attachment's contents don't match its file type.");

        Directory.CreateDirectory(_folder);
        var stored = $"{Guid.NewGuid():N}{ext.ToLowerInvariant()}";
        await using (var output = System.IO.File.Create(Path.Combine(_folder, stored)))
        await using (var input = file.OpenReadStream())
            await input.CopyToAsync(output);
        return (stored, contentType, null);
    }

    private void DeleteStoredFile(string stored)
    {
        if (string.IsNullOrEmpty(stored)) return;
        var path = Path.Combine(_folder, stored);
        if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
    }

    /// <summary>Checks the first bytes, so a renamed file of another kind is refused.</summary>
    private static async Task<bool> LooksLikeAsync(IFormFile file, string ext)
    {
        var head = new byte[8];
        await using var s = file.OpenReadStream();
        var n = await s.ReadAsync(head);
        if (n < 4) return false;
        return ext.ToLowerInvariant() switch
        {
            ".pdf" => head[0] == '%' && head[1] == 'P' && head[2] == 'D' && head[3] == 'F',
            ".png" => head[0] == 0x89 && head[1] == 'P' && head[2] == 'N' && head[3] == 'G',
            _ => head[0] == 0xFF && head[1] == 0xD8, // JPEG
        };
    }

    private string? UserId() => User.FindFirst("sub")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;

    private async Task AuditAsync(string action, MakeUpClass m, string details)
    {
        _db.AuditLogs.Add(new AuditLog
        {
            UserId = UserId(),
            Action = action,
            EntityType = nameof(MakeUpClass),
            EntityId = m.MakeUpId.ToString(CultureInfo.InvariantCulture),
            Details = details,
            IpAddress = this.CallerIp(),
        });
        await _db.SaveChangesAsync();
    }
}
