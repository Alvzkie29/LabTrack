# LabTrack capstone demo guide

## What is loaded

| Lab | PCs | Classes | Purpose |
| --- | --- | --- | --- |
| CL1 | CL1-PC01 … CL1-PC40 | Full Mon–Fri timetable | Seeded demo data |
| CL2 | CL2-PC01 … CL2-PC40 | Full Mon–Fri timetable | Seeded demo data |
| CL3 | CL3-PC01 … CL3-PC40 | Full Mon–Fri timetable | Seeded demo data |
| CL4 | CL4-PC01 … CL4-PC40 | Full Mon–Fri timetable | Seeded demo data |
| CL5 | CL5-PC01 … CL5-PC40 | **None** | Filled live with the import in `demo-data/cl5` |

200 PCs in all. CL1–CL4 have classes every weekday in the Laboratory Management Office's time slots:
8:00–10:00, 10:00–12:00, 1:30–3:30, 3:30–5:30, 5:30–7:30 and 7:30–9:30 (Mon/Wed and Tue/Thu twice a week
for 2 hours, Friday once for 4 hours: 8–12, 1:30–5:30, 5:30–9:30). Nothing is scheduled during the
12:00–1:30 lunch break, so do the student login part of the demo outside lunch. They also have past
confirmed sessions and attendance since the start of the semester, so the Dashboard, Compliance Report,
At Risk and Faculty Progress pages show a mix of compliant, at-risk and non-compliant classes.

The data is created by `LabTrack.API/Data/DbSeeder.DemoLabs.cs` when the API starts (in
Development, or with `"DemoData": { "Seed": true }` in `appsettings.json` on an installed server).
It runs once and keeps any existing records.

## Accounts

| Role | Login (School ID or email) | Password |
| --- | --- | --- |
| Administrator | `ADMIN-0001` / `admin@labtrack.local` | `Admin@12345` |
| Custodian | `CUST-0001` / `custodian@labtrack.local` | `Custodian@123` |
| Lab Assistant | `ASST-0001` / `assistant@labtrack.local` | `Assistant@123` |
| Faculty (PIN `1234`) | `FAC-0001` … `FAC-0009` | `Faculty@123` |
| Students | `2026-1001` … `2026-1350` | `Student@123` |

### Demo students for the PC agent

Each is on the class list of **every** class in their lab, so logging in on that lab's PC always
finds a class to confirm.

| Lab | Student ID | Name | Password |
| --- | --- | --- | --- |
| CL1 | `2026-9001` (or `2026-0001`, Juan Dela Cruz) | Andrea Lopez | `Student@123` |
| CL2 | `2026-9002` | Bryan Manalo | `Student@123` |
| CL3 | `2026-9003` | Clarisse Ocampo | `Student@123` |
| CL4 | `2026-9004` | Daniel Rivera | `Student@123` |
| CL5 | `2026-9005` (created by the CL5 class-list import) | Elena Santos | `Lab@2026-9005`, must change on first login |

Set the agent's `agent.config.json` to a PC of that lab, e.g. `"PcIdentifier": "CL3-PC01", "LabId": 3`. Lab IDs: CL1 = 1, CL2 = 2, CL3 = 3, CL4 = 4, CL5 = 5.

## CL5 live import (in the dashboard, as the Custodian)

1. **Import → Lab schedule**: upload `demo-data/cl5/cl5-lab-schedule.csv` for the active semester.
   It creates 15 CL5 classes (4901–4915, Monday to Friday, 8:00 AM–9:30 PM in the office's time slots, nothing during the 12:00–1:30 lunch break) and 4 new subjects.
2. **Import → Class list**: choose the CL5 class (e.g. `4901 · IT321`) and upload `demo-data/cl5/rosters/roster-<class>.csv`.
   Each list has 30 students; their accounts are created with the password `Lab@<StudentId>`.
3. **Assign the faculty** of the class (the import does not set it).
4. On a CL5 PC, log in as `2026-9005` / `Lab@2026-9005`: the agent asks for a new password,
   then recommends the class that is on now.

Tip: import the class list of the class that is running at demo time (see the times in the schedule file).

## Resetting before the demo

Two backups are in `C:\Program Files\Microsoft SQL Server\MSSQL17.SQLEXPRESS\MSSQL\Backup\`:

- `LabTrackDb-demo-ready-20261214.bak`: the demo-ready database (CL1–CL4 seeded in the office time slots, CL5 empty; made 2026-12-14).
  **Restore this after a rehearsal** to undo what the rehearsal imported into CL5.
- `LabTrackDb-before-demo-seed-20261213.bak`: the database as it was before any demo data was added.

Stop the API first, then restore (PowerShell):

```powershell
sqlcmd -S .\SQLEXPRESS -E -C -Q "ALTER DATABASE LabTrackDb SET SINGLE_USER WITH ROLLBACK IMMEDIATE; RESTORE DATABASE LabTrackDb FROM DISK='LabTrackDb-demo-ready-20261214.bak' WITH REPLACE; ALTER DATABASE LabTrackDb SET MULTI_USER;"
```
