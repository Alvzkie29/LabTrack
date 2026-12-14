using LabTrack.Api.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace LabTrack.Api.Data;

/// <summary>
/// Capstone demo data. Five laboratories, CL1 to CL5, with 40 PCs each (200 in all).
/// CL1 to CL4 get a full Monday-to-Friday timetable in the Laboratory Management Office's time slots
/// (8:00 AM to 9:30 PM, nothing in the 12:00-1:30 lunch break, so a class is open whenever the demo
/// runs outside lunch), faculty, students, class lists, and past confirmed sessions with
/// attendance, so the reports, compliance and progress pages have real numbers. CL5 is left with
/// no classes: it is filled live during the demo by importing demo-data/cl5.
///
/// Additive and safe to run repeatedly: existing records are kept, new classes only take free time
/// slots, and the classes are created only once (when CL3 has no classes yet).
/// </summary>
public static partial class DbSeeder
{
    private const string DemoPassword = "Student@123";
    private const string DemoFacultyPassword = "Faculty@123";
    private const int PcsPerLab = 40;
    private const int LabUtcOffsetHours = 8; // Philippine time

    public static async Task SeedDemoLabsAsync(IServiceProvider services)
    {
        var db = services.GetRequiredService<ApplicationDbContext>();
        var userManager = services.GetRequiredService<UserManager<ApplicationUser>>();
        var log = services.GetRequiredService<ILoggerFactory>().CreateLogger("DemoSeed");

        // ---------------- 1. Laboratories CL1 to CL5, 40 PCs each ----------------
        var takenPcIds = (await db.Workstations.Select(w => w.PcIdentifier).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var labs = new List<Laboratory>();
        for (var n = 1; n <= 5; n++)
        {
            var code = $"CL{n}";
            var lab = await db.Laboratories.Include(l => l.Workstations).FirstOrDefaultAsync(l => l.RoomCode == code);
            if (lab is null)
            {
                lab = new Laboratory { Name = $"Computer Laboratory {n}", RoomCode = code, Capacity = PcsPerLab, IsActive = true };
                db.Laboratories.Add(lab);
            }
            lab.IsActive = true;
            if (lab.Capacity < PcsPerLab) lab.Capacity = PcsPerLab;

            for (var i = 1; i <= PcsPerLab; i++)
            {
                var pcId = $"{code}-PC{i:00}";
                var seat = $"PC-{i:00}";
                if (takenPcIds.Contains(pcId) || lab.Workstations.Any(w => w.SeatLabel == seat)) continue;
                lab.Workstations.Add(new Workstation { PcIdentifier = pcId, SeatLabel = seat, IsActive = true });
                takenPcIds.Add(pcId);
            }
            labs.Add(lab);
        }
        await db.SaveChangesAsync();

        var ay = await db.AcademicYears.FirstOrDefaultAsync(a => a.IsActive);
        if (ay is null) return;

        // The classes are made once. CL3 having classes means this already ran.
        var cl3 = labs[2].LabId;
        if (await db.SectionSchedules.AnyAsync(m => m.LabId == cl3 && m.CourseSection.AyId == ay.AyId)) return;

        log.LogInformation("Seeding the capstone demo data for CL1 to CL4 (CL5 is kept for the import)...");

        // ---------------- 2. Subjects ----------------
        var subjectList = new (string Code, string Title)[]
        {
            ("IT101", "Introduction to Computing"),
            ("IT102", "Computer Programming 1"),
            ("IT103", "Computer Programming 2"),
            ("IT211", "Data Structures and Algorithms"),
            ("IT212", "Networking Fundamentals"),
            ("IT213", "Web Development"),
            ("IT214", "Database Management Systems"),
            ("IT215", "Object-Oriented Programming"),
            ("IT216", "Operating Systems"),
            ("IT217", "Systems Analysis and Design"),
            ("IT311", "Mobile Application Development"),
            ("IT312", "Information Assurance and Security"),
            ("IT313", "Software Engineering"),
            ("IT314", "Systems Integration and Architecture"),
        };
        var existingSubjects = await db.Subjects.ToDictionaryAsync(s => s.Code);
        var subjects = new List<Subject>();
        foreach (var (code, title) in subjectList)
        {
            if (!existingSubjects.TryGetValue(code, out var subject))
            {
                subject = new Subject { Code = code, Title = title, Units = 3, RequiredHours = 54m, TermWeeks = 18 };
                db.Subjects.Add(subject);
            }
            subjects.Add(subject);
        }
        await db.SaveChangesAsync();

        // ---------------- 3. Faculty ----------------
        var facultyNames = new (string First, string Last)[]
        {
            ("Ramon", "Villanueva"), ("Liza", "Fernandez"), ("Jerome", "Castillo"), ("Patricia", "Navarro"),
            ("Mark Anthony", "Torres"), ("Grace", "Aquino"), ("Dennis", "Ramos"), ("Kristine", "Mercado"),
        };
        var faculty = new List<ApplicationUser>();
        for (var i = 0; i < facultyNames.Length; i++)
        {
            var (first, last) = facultyNames[i];
            var email = $"{char.ToLowerInvariant(first[0])}{last.ToLowerInvariant()}@labtrack.local";
            faculty.Add(await EnsureUserAsync(userManager, email, first, last, $"FAC-{i + 2:0000}",
                DemoFacultyPassword, "Faculty", pin: "1234"));
        }
        var finalConfirmer = await db.Users.FirstOrDefaultAsync(u => u.SchoolId == "CUST-0001");

        // ---------------- 4. Students: 10 class blocks of 35, plus one demo student per lab ----------------
        string[] firstNames =
        {
            "Angelo", "Bea", "Carl", "Danica", "Elijah", "Faith", "Gabriel", "Hannah", "Ivan", "Jasmine",
            "Kenneth", "Lea", "Marco", "Nicole", "Oliver", "Patricia", "Quinn", "Rhea", "Samuel", "Trisha",
            "Vince", "Wena", "Xavier", "Yna", "Zack", "Aira", "Bryan", "Camille", "Daryl", "Erica",
            "Francis", "Gwen", "Harold", "Isabel", "Joshua", "Kyla", "Lance", "Mikaela", "Nathan", "Pia",
        };
        string[] lastNames =
        {
            "Abad", "Bautista", "Cruz", "Dizon", "Estrada", "Flores", "Gonzales", "Hernandez", "Ignacio", "Jimenez",
            "Lopez", "Manalo", "Natividad", "Ocampo", "Pascual", "Quiambao", "Rivera", "Salazar", "Tan", "Uy",
            "Valdez", "Yap", "Zamora", "Alcantara", "Buenaventura", "Cabrera", "De Guzman", "Espino", "Francisco", "Galang",
            "Lim", "Macaraeg", "Nepomuceno", "Ortega", "Perez", "Quinto", "Reyes", "Santiago", "Tolentino", "Velasco",
        };

        var hasher = new PasswordHasher<ApplicationUser>();
        var passwordHash = hasher.HashPassword(new ApplicationUser(), DemoPassword); // one hash, reused: same password
        var studentRoleId = await db.Roles.Where(r => r.Name == "Student").Select(r => r.Id).FirstAsync();
        var existingIds = (await db.Users.Select(u => u.SchoolId).ToListAsync()).ToHashSet();

        ApplicationUser NewStudent(string schoolId, string first, string last)
        {
            var email = $"{schoolId.ToLowerInvariant()}@student.labtrack.local";
            var user = new ApplicationUser
            {
                UserName = email,
                NormalizedUserName = userManager.NormalizeName(email),
                Email = email,
                NormalizedEmail = userManager.NormalizeEmail(email),
                EmailConfirmed = true,
                PasswordHash = passwordHash,
                SecurityStamp = Guid.NewGuid().ToString("N").ToUpperInvariant(),
                ConcurrencyStamp = Guid.NewGuid().ToString(),
                LockoutEnabled = true,
                FirstName = first,
                LastName = last,
                SchoolId = schoolId,
                IsActive = true,
                MustChangePassword = false,
            };
            db.Users.Add(user);
            db.UserRoles.Add(new IdentityUserRole<string> { UserId = user.Id, RoleId = studentRoleId });
            return user;
        }

        const int cohorts = 10, perCohort = 35;
        var cohortStudents = new List<List<string>>();
        var n2 = 0;
        for (var c = 0; c < cohorts; c++)
        {
            var members = new List<string>();
            for (var k = 0; k < perCohort; k++, n2++)
            {
                var schoolId = $"2026-{1001 + n2}";
                var existing = existingIds.Contains(schoolId) ? await db.Users.FirstAsync(u => u.SchoolId == schoolId) : null;
                var user = existing ?? NewStudent(schoolId, firstNames[n2 % firstNames.Length], lastNames[(n2 * 7 + n2 / 40) % lastNames.Length]);
                members.Add(user.Id);
            }
            cohortStudents.Add(members);
        }

        // One demo student per lab, on the class list of every class in that lab, so whatever the
        // time of the demo, logging in on that lab's PC finds a class to confirm.
        var demoStudentNames = new (string Id, string First, string Last)[]
        {
            ("2026-9001", "Andrea", "Lopez"), ("2026-9002", "Bryan", "Manalo"),
            ("2026-9003", "Clarisse", "Ocampo"), ("2026-9004", "Daniel", "Rivera"),
        };
        var demoStudents = new List<string>();
        foreach (var (id, first, last) in demoStudentNames)
        {
            var existing = existingIds.Contains(id) ? await db.Users.FirstAsync(u => u.SchoolId == id) : null;
            demoStudents.Add((existing ?? NewStudent(id, first, last)).Id);
        }
        var juan = await db.Users.Where(u => u.SchoolId == "2026-0001").Select(u => u.Id).FirstOrDefaultAsync();
        await db.SaveChangesAsync();

        // ---------------- 5. Timetable for CL1 to CL4 ----------------
        // The office's time slots, as on its weekly monitoring sheet: 800M-1000M, 1000M-1200A, 130A-330A,
        // 330A-530E, 530E-730E and 730E-930E. No class in the 12:00-1:30 lunch break.
        // Mon/Wed and Tue/Thu classes meet twice a week for 2 hours; Friday classes once for 4 hours.
        static (TimeOnly, TimeOnly) B(int h1, int m1, int h2, int m2) => (new TimeOnly(h1, m1), new TimeOnly(h2, m2));
        var pairBlocks = new[] { B(8, 0, 10, 0), B(10, 0, 12, 0), B(13, 30, 15, 30), B(15, 30, 17, 30), B(17, 30, 19, 30), B(19, 30, 21, 30) };
        var fridayBlocks = new[] { B(8, 0, 12, 0), B(13, 30, 17, 30), B(17, 30, 21, 30) };
        var patterns = new (DayOfWeek[] Days, (TimeOnly Start, TimeOnly End)[] Blocks)[]
        {
            (new[] { DayOfWeek.Monday, DayOfWeek.Wednesday }, pairBlocks),
            (new[] { DayOfWeek.Tuesday, DayOfWeek.Thursday }, pairBlocks),
            (new[] { DayOfWeek.Friday }, fridayBlocks),
        };

        var demoLabIds = labs.Take(4).Select(l => l.LabId).ToList();
        var taken = await db.SectionSchedules
            .Where(m => m.CourseSection.AyId == ay.AyId && demoLabIds.Contains(m.LabId))
            .Select(m => new { m.LabId, m.DayOfWeek, m.StartTime, m.EndTime }).ToListAsync();
        var usedCodes = (await db.CourseSections.Where(c => c.AyId == ay.AyId).Select(c => c.SectionCode).ToListAsync()).ToHashSet();

        var rng = new Random(2026); // fixed seed: the same demo data every time
        var today = DateTime.UtcNow.AddHours(LabUtcOffsetHours).Date;
        var nextCode = 4101;
        var cohortLoad = new int[cohorts];
        int sectionsMade = 0, confirmationsMade = 0, attendanceMade = 0;

        for (var labIdx = 0; labIdx < 4; labIdx++)
        {
            var lab = labs[labIdx];
            var pcs = await db.Workstations.Where(w => w.LabId == lab.LabId && w.IsActive)
                .OrderBy(w => w.PcIdentifier).Select(w => w.WorkstationId).ToListAsync();

            for (var p = 0; p < patterns.Length; p++)
            {
                var (days, blocks) = patterns[p];
                for (var b = 0; b < blocks.Length; b++)
                {
                    var (start, end) = blocks[b];
                    // Only the days of this pattern that are free in this lab at this time. When an
                    // existing class already has one of the two days, the new class meets on the other.
                    var freeDays = days.Where(d => !taken.Any(m => m.LabId == lab.LabId && m.DayOfWeek == d.ToString()
                        && m.StartTime < end && start < m.EndTime)).ToArray();
                    if (freeDays.Length == 0) continue;

                    while (usedCodes.Contains(nextCode.ToString())) nextCode++;
                    var code = (nextCode++).ToString();
                    usedCodes.Add(code);

                    // At any one time the four labs get different faculty and different student blocks.
                    var teacher = faculty[(labIdx * 2 + b + p) % faculty.Count];
                    var cohort = (labIdx * 2 + b + p * 3) % cohorts;
                    var subject = subjects[(cohort + 3 * cohortLoad[cohort]++) % subjects.Count];

                    var section = new CourseSection
                    {
                        SectionCode = code,
                        SubjectId = subject.SubjectId,
                        FacultyId = teacher.Id,
                        AyId = ay.AyId,
                        LectureRoom = $"RM {301 + (labIdx * 10 + b) % 40}",
                        Schedules = freeDays.Select(d => new SectionSchedule
                        {
                            LabId = lab.LabId, DayOfWeek = d.ToString(), StartTime = start, EndTime = end
                        }).ToList(),
                    };
                    db.CourseSections.Add(section);
                    await db.SaveChangesAsync();

                    var roster = new List<string>(cohortStudents[cohort]) { demoStudents[labIdx] };
                    if (labIdx == 0 && juan is not null && !roster.Contains(juan)) roster.Add(juan);
                    db.SectionEnrollments.AddRange(roster.Select(id => new SectionEnrollment { SectionId = section.SectionId, StudentId = id }));

                    // ---- Past sessions: how well each class has kept up with its lab hours ----
                    // Half are on track, a third are slipping, the rest are behind. Near the end of the
                    // semester the on-track twice-a-week 2-hour classes are Compliant; the others are At risk or Non-compliant.
                    var profile = sectionsMade % 6;
                    var holdRate = profile <= 2 ? 0.96 : profile <= 4 ? 0.74 : 0.5;
                    var hours = (decimal)(end - start).TotalHours;
                    var confirmed = 0m;

                    for (var date = ay.StartDate.Date; date < today && date <= ay.EndDate.Date; date = date.AddDays(1))
                    {
                        if (!freeDays.Contains(date.DayOfWeek) || rng.NextDouble() > holdRate) continue;

                        var endUtc = date.Add(end.ToTimeSpan()).AddHours(-LabUtcOffsetHours);
                        db.SessionConfirmations.Add(new SessionConfirmation
                        {
                            SectionId = section.SectionId,
                            SessionType = SessionType.Physical,
                            SessionDate = date,
                            FacultyConfirmedBy = teacher.Id,
                            FacultyConfirmedAt = endUtc.AddMinutes(-5),
                            FinalConfirmedBy = finalConfirmer?.Id,
                            FinalConfirmedAt = endUtc.AddMinutes(30),
                            HoursCredited = hours,
                            CreatedAt = endUtc.AddMinutes(-5),
                        });
                        confirmed += hours;
                        confirmationsMade++;

                        var startUtc = date.Add(start.ToTimeSpan()).AddHours(-LabUtcOffsetHours);
                        for (var s = 0; s < roster.Count; s++)
                        {
                            if (rng.NextDouble() > 0.9) continue; // about 1 in 10 absent
                            db.AttendanceSessions.Add(new AttendanceSession
                            {
                                StudentId = roster[s],
                                SectionId = section.SectionId,
                                WorkstationId = pcs[s % pcs.Count],
                                LoginTime = startUtc.AddMinutes(rng.Next(-10, 16)),
                            });
                            attendanceMade++;
                        }
                    }

                    var progress = new ChedComplianceProgress
                    {
                        SectionId = section.SectionId,
                        ConfirmedHoursTotal = confirmed,
                        RequiredHours = subject.RequiredHours,
                    };
                    progress.RecomputeStatus();
                    db.ChedComplianceProgresses.Add(progress);

                    await db.SaveChangesAsync();
                    db.ChangeTracker.Clear();
                    sectionsMade++;
                }
            }
        }

        // The demo students also go on the class lists of the classes that were already in their lab,
        // so the demo login works in every time slot of the day.
        for (var labIdx = 0; labIdx < 4; labIdx++)
        {
            var labId = labs[labIdx].LabId;
            var students = new List<string> { demoStudents[labIdx] };
            if (labIdx == 0 && juan is not null) students.Add(juan);
            var sectionIds = await db.SectionSchedules
                .Where(m => m.LabId == labId && m.CourseSection.AyId == ay.AyId)
                .Select(m => m.SectionId).Distinct().ToListAsync();
            var already = await db.SectionEnrollments
                .Where(e => sectionIds.Contains(e.SectionId) && students.Contains(e.StudentId))
                .Select(e => new { e.SectionId, e.StudentId }).ToListAsync();
            foreach (var sectionId in sectionIds)
                foreach (var studentId in students)
                    if (!already.Any(a => a.SectionId == sectionId && a.StudentId == studentId))
                        db.SectionEnrollments.Add(new SectionEnrollment { SectionId = sectionId, StudentId = studentId });
        }
        await db.SaveChangesAsync();

        log.LogInformation(
            "Demo data ready: {Sections} classes, {Confirmations} past sessions, {Attendance} attendance records. CL5 has no classes, for the import.",
            sectionsMade, confirmationsMade, attendanceMade);
    }
}
