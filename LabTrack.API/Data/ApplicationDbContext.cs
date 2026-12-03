using LabTrack.Api.Models;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace LabTrack.Api.Data;

public class ApplicationDbContext : IdentityDbContext<ApplicationUser>
{
    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : base(options) { }

    public DbSet<Laboratory> Laboratories => Set<Laboratory>();
    public DbSet<Workstation> Workstations => Set<Workstation>();
    public DbSet<AcademicYear> AcademicYears => Set<AcademicYear>();
    public DbSet<Subject> Subjects => Set<Subject>();
    public DbSet<CourseSection> CourseSections => Set<CourseSection>();
    public DbSet<SessionConfirmation> SessionConfirmations => Set<SessionConfirmation>();
    public DbSet<ChedComplianceProgress> ChedComplianceProgresses => Set<ChedComplianceProgress>();
    public DbSet<RemedialRecommendation> RemedialRecommendations => Set<RemedialRecommendation>();
    public DbSet<AttendanceSession> AttendanceSessions => Set<AttendanceSession>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<SectionEnrollment> SectionEnrollments => Set<SectionEnrollment>();
    public DbSet<SectionSchedule> SectionSchedules => Set<SectionSchedule>();
    public DbSet<SessionStatus> SessionStatuses => Set<SessionStatus>();
    public DbSet<MakeUpClass> MakeUpClasses => Set<MakeUpClass>();
    public DbSet<LabReassignment> LabReassignments => Set<LabReassignment>();
    public DbSet<ReminderLog> ReminderLogs => Set<ReminderLog>();
    public DbSet<AppSetting> AppSettings => Set<AppSetting>();
    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        // ---- Explicit primary keys ----
        // EF Core only auto-detects "Id" or "{ClassName}Id" as a PK by convention. Several
        // entities here use ERD-matching key names that don't fit that pattern, so they need
        // to be configured explicitly.
        builder.Entity<AcademicYear>().HasKey(a => a.AyId);
        builder.Entity<Laboratory>().HasKey(l => l.LabId);
        builder.Entity<CourseSection>().HasKey(c => c.SectionId);
        builder.Entity<SessionConfirmation>().HasKey(sc => sc.ConfirmationId);
        builder.Entity<ChedComplianceProgress>().HasKey(p => p.ProgressId);
        builder.Entity<RemedialRecommendation>().HasKey(r => r.RecommendationId);
        builder.Entity<AttendanceSession>().HasKey(a => a.AttendanceId);
        builder.Entity<AuditLog>().HasKey(a => a.AuditId);

        // ---- Users ----
        builder.Entity<ApplicationUser>()
            .HasIndex(u => u.SchoolId)
            .IsUnique();

        builder.Entity<ApplicationUser>()
            .HasOne(u => u.SupervisingCustodian)
            .WithMany()
            .HasForeignKey(u => u.SupervisingCustodianId)
            .OnDelete(DeleteBehavior.Restrict);

        // ---- Laboratories / Workstations ----
        builder.Entity<Workstation>()
            .HasOne(w => w.Laboratory)
            .WithMany(l => l.Workstations)
            .HasForeignKey(w => w.LabId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Entity<Workstation>()
            .HasIndex(w => w.PcIdentifier)
            .IsUnique();

        // A seat label only needs to be unique within its own lab (e.g. two different labs can
        // both have a seat "A1"), not globally — hence the composite index rather than a plain
        // unique index on SeatLabel alone.
        builder.Entity<Workstation>()
            .HasIndex(w => new { w.LabId, w.SeatLabel })
            .IsUnique();

        // ---- Academic Years / Subjects ----
        builder.Entity<Subject>()
            .HasIndex(s => s.Code)
            .IsUnique();

        // ---- Course Sections ----
        // A class code is unique within an academic year, but can repeat in a later term.
        builder.Entity<CourseSection>()
            .HasIndex(c => new { c.AyId, c.SectionCode })
            .IsUnique();

        builder.Entity<CourseSection>()
            .HasOne(c => c.Subject)
            .WithMany(s => s.CourseSections)
            .HasForeignKey(c => c.SubjectId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Entity<CourseSection>()
            .HasOne(c => c.AcademicYear)
            .WithMany(a => a.CourseSections)
            .HasForeignKey(c => c.AyId)
            .OnDelete(DeleteBehavior.Restrict);

        // NEW: which faculty member is assigned (nullable until assigned)
        builder.Entity<CourseSection>()
            .HasOne(c => c.Faculty)
            .WithMany()
            .HasForeignKey(c => c.FacultyId)
            .OnDelete(DeleteBehavior.SetNull);

        // ---- Session Confirmations ----
        builder.Entity<SessionConfirmation>()
            .HasOne(sc => sc.CourseSection)
            .WithMany(c => c.SessionConfirmations)
            .HasForeignKey(sc => sc.SectionId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Entity<SessionConfirmation>()
            .HasOne(sc => sc.FacultyConfirmedByUser)
            .WithMany()
            .HasForeignKey(sc => sc.FacultyConfirmedBy)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Entity<SessionConfirmation>()
            .HasOne(sc => sc.FinalConfirmedByUser)
            .WithMany()
            .HasForeignKey(sc => sc.FinalConfirmedBy)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Entity<SessionConfirmation>()
            .Property(sc => sc.SessionType)
            .HasConversion<string>()
            .HasMaxLength(20);

        // An offline confirmation uploaded twice by a Master PC is stored once.
        builder.Entity<SessionConfirmation>()
            .HasIndex(sc => sc.OfflineConfirmationId)
            .IsUnique()
            .HasFilter("[OfflineConfirmationId] IS NOT NULL");

        // ---- CHED Compliance (one-to-one with CourseSection) ----
        builder.Entity<ChedComplianceProgress>()
            .HasOne(p => p.CourseSection)
            .WithOne()
            .HasForeignKey<ChedComplianceProgress>(p => p.SectionId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Entity<ChedComplianceProgress>()
            .HasIndex(p => p.SectionId)
            .IsUnique();

        // ---- Remedial Recommendations ----
        builder.Entity<RemedialRecommendation>()
            .HasOne(r => r.CourseSection)
            .WithMany()
            .HasForeignKey(r => r.SectionId)
            .OnDelete(DeleteBehavior.Cascade);

        // ---- Attendance Sessions ----
        builder.Entity<AttendanceSession>()
            .HasOne(a => a.Student)
            .WithMany()
            .HasForeignKey(a => a.StudentId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Entity<AttendanceSession>()
            .HasOne(a => a.Workstation)
            .WithMany(w => w.AttendanceSessions)
            .HasForeignKey(a => a.WorkstationId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Entity<AttendanceSession>()
            .HasOne(a => a.CourseSection)
            .WithMany(c => c.AttendanceSessions)
            .HasForeignKey(a => a.SectionId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Entity<AttendanceSession>()
            .HasIndex(a => a.OfflineId)
            .IsUnique();

        // ---- Audit Log ----
        builder.Entity<AuditLog>()
            .HasOne(a => a.User)
            .WithMany()
            .HasForeignKey(a => a.UserId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.Entity<AuditLog>()
            .HasIndex(a => new { a.EntityType, a.EntityId });

        builder.Entity<AuditLog>()
            .HasIndex(a => a.Timestamp)
            .IsDescending();

        // ---- Section Enrollments (class roster) ----
        builder.Entity<SectionEnrollment>().HasKey(e => e.EnrollmentId);

        builder.Entity<SectionEnrollment>()
            .HasOne(e => e.CourseSection)
            .WithMany(c => c.Enrollments)
            .HasForeignKey(e => e.SectionId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Entity<SectionEnrollment>()
            .HasOne(e => e.Student)
            .WithMany()
            .HasForeignKey(e => e.StudentId)
            .OnDelete(DeleteBehavior.Restrict);

        // A student can be on a section's roster only once.
        builder.Entity<SectionEnrollment>()
            .HasIndex(e => new { e.SectionId, e.StudentId })
            .IsUnique();
        // ---- Section Schedules (lab meetings) ----
        builder.Entity<SectionSchedule>().HasKey(s => s.ScheduleId);

        builder.Entity<SectionSchedule>()
            .HasOne(s => s.CourseSection)
            .WithMany(c => c.Schedules)
            .HasForeignKey(s => s.SectionId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Entity<SectionSchedule>()
            .HasOne(s => s.Laboratory)
            .WithMany(l => l.Schedules)
            .HasForeignKey(s => s.LabId)
            .OnDelete(DeleteBehavior.Restrict);

        // The lookup the agent runs at every login: the meetings in this lab on this day.
        builder.Entity<SectionSchedule>()
            .HasIndex(s => new { s.LabId, s.DayOfWeek });

        // ---- Make-up classes ----
        // Removed with their class; a laboratory or user with make-ups on record can't be deleted.
        builder.Entity<MakeUpClass>().HasKey(m => m.MakeUpId);

        builder.Entity<MakeUpClass>()
            .HasOne(m => m.CourseSection)
            .WithMany(c => c.MakeUpClasses)
            .HasForeignKey(m => m.SectionId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Entity<MakeUpClass>()
            .HasOne(m => m.Laboratory)
            .WithMany()
            .HasForeignKey(m => m.LabId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Entity<MakeUpClass>()
            .HasOne(m => m.CreatedByUser)
            .WithMany()
            .HasForeignKey(m => m.CreatedBy)
            .OnDelete(DeleteBehavior.Restrict);

        // ---- Lab reassignments ----
        // Removed with the class using the lab; the other links block deletion, so a released
        // class, a lab or a user with reassignments on record keeps its history.
        builder.Entity<LabReassignment>().HasKey(r => r.ReassignmentId);

        builder.Entity<LabReassignment>()
            .HasOne(r => r.Laboratory)
            .WithMany()
            .HasForeignKey(r => r.LabId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Entity<LabReassignment>()
            .HasOne(r => r.CourseSection)
            .WithMany()
            .HasForeignKey(r => r.SectionId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Entity<LabReassignment>()
            .HasOne(r => r.ReleasedSection)
            .WithMany()
            .HasForeignKey(r => r.ReleasedSectionId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Entity<LabReassignment>()
            .HasOne(r => r.MakeUpClass)
            .WithMany()
            .HasForeignKey(r => r.MakeUpId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Entity<LabReassignment>()
            .HasOne(r => r.Faculty)
            .WithMany()
            .HasForeignKey(r => r.FacultyId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Entity<LabReassignment>()
            .HasOne(r => r.CreatedByUser)
            .WithMany()
            .HasForeignKey(r => r.CreatedBy)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
