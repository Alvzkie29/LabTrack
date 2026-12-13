using LabTrack.Api.Data;
using LabTrack.Api.Models;
using LabTrack.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LabTrack.Api.Controllers;

public class CreateSubjectDto
{
    public string Code { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public int Units { get; set; }
    /// <summary>Ignored: required hours come from the lab hours a week in Settings (password-protected).</summary>
    public decimal RequiredHours { get; set; }
    public int TermWeeks { get; set; }
}

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class SubjectsController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    public SubjectsController(ApplicationDbContext db) => _db = db;

    [HttpGet]
    public async Task<IActionResult> GetAll() => Ok(await _db.Subjects.ToListAsync());

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id)
    {
        var subject = await _db.Subjects.FindAsync(id);
        return subject is null ? NotFound() : Ok(subject);
    }

    [HttpPost]
    [Authorize(Roles = "Administrator")]
    public async Task<IActionResult> Create(CreateSubjectDto dto)
    {
        if (await _db.Subjects.AnyAsync(s => s.Code == dto.Code))
            return BadRequest("A subject with this code already exists.");

        var subject = new Subject
        {
            Code = dto.Code,
            Title = dto.Title,
            Description = dto.Description,
            Units = dto.Units,
            // Lab hours a week x weeks; a subject's hours a week are changed in Settings with a password.
            RequiredHours = LabHoursPolicy.RequiredHours(await LabHoursPolicy.DefaultHoursPerWeekAsync(_db), dto.TermWeeks),
            TermWeeks = dto.TermWeeks
        };

        _db.Subjects.Add(subject);
        await _db.SaveChangesAsync();
        return CreatedAtAction(nameof(Get), new { id = subject.SubjectId }, new
        {
            subject.SubjectId,
            subject.Code,
            subject.Title,
            subject.Description,
            subject.Units,
            subject.RequiredHours,
            subject.TermWeeks
        });
    }

    [HttpPut("{id:int}")]
    [Authorize(Roles = "Administrator")]
    public async Task<IActionResult> Update(int id, CreateSubjectDto dto)
    {
        var subject = await _db.Subjects.FindAsync(id);
        if (subject is null) return NotFound();

        subject.Title = dto.Title;
        subject.Description = dto.Description;
        subject.Units = dto.Units;
        // The subject keeps its lab hours a week; a different term length changes its required hours.
        // Hours a week themselves change only in Settings, after the password is entered again.
        if (dto.TermWeeks != subject.TermWeeks)
        {
            var hoursPerWeek = subject.TermWeeks > 0 ? LabHoursPolicy.HoursPerWeek(subject) : await LabHoursPolicy.DefaultHoursPerWeekAsync(_db);
            subject.TermWeeks = dto.TermWeeks;
            subject.RequiredHours = LabHoursPolicy.RequiredHours(hoursPerWeek, dto.TermWeeks);
            await _db.SaveChangesAsync();
            await LabHoursPolicy.RecomputeActiveSemesterAsync(_db, [subject.SubjectId]);
        }

        await _db.SaveChangesAsync();
        return Ok(new
        {
            subject.SubjectId,
            subject.Code,
            subject.Title,
            subject.Description,
            subject.Units,
            subject.RequiredHours,
            subject.TermWeeks
        });
    }
}