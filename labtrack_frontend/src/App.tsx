/// <reference types="vite/client" />

import { BrowserRouter, Routes, Route } from "react-router-dom";
import { QueryClientProvider } from "@tanstack/react-query";
import { queryClient } from "@/api/queryClient";
import { AuthProvider } from "@/contexts/AuthContext";
import { RoleProvider } from "@/contexts/RoleContext";
import { RequireAuth } from "@/components/RequireAuth";

import { StaffLoginPage } from "@/pages/auth/StaffLogin";
import { PinStationPage } from "@/pages/station/PinStation";
import { StationRedirect } from "@/components/StationRedirect";

import { AppLayout } from "@/pages/client/AppLayout";
import { DashboardPage } from "@/pages/client/Dashboard";
import { WorkstationsPage } from "@/pages/client/Workstation";
import { CoursesPage } from "@/pages/client/Courses";
import { CourseDetailPage } from "@/pages/client/CourseSection";
import { AtRiskPage } from "@/pages/client/AtRisk";
import { FacultyProgressPage } from "@/pages/client/FacultyProgress";
import { SchedulePage } from "@/pages/client/Schedule";
import { AuditLogPage } from "@/pages/client/AuditLog";
import { ComplianceReportPage } from "@/pages/client/ComplianceReport";
import { ImportsPage } from "@/pages/client/Imports";
import { ConfirmSessionsPage } from "@/pages/client/ConfirmSession";
import { AttendanceReportsPage } from "@/pages/client/AttendanceReport";
import { ClassStatusPage } from "@/pages/client/ClassStatus";
import { WeeklyReportPage } from "@/pages/client/WeeklyReport";
import { OfficialFormsPage } from "@/pages/client/OfficialForms";
import { AcademicYearsPage } from "@/pages/client/AcademicYears";
import { LaboratoriesPage } from "@/pages/client/Laboratories";
import { MakeUpClassesPage } from "@/pages/client/MakeUpClasses";
import { LabReassignmentsPage } from "@/pages/client/LabReassignments";
import { EmailRemindersPage } from "@/pages/client/EmailReminders";
import { UsersPage } from "@/pages/client/Users";
import { SettingsPage } from "@/pages/client/Settings";

import { NotFound } from "@/pages/public/NotFound";
import { Toaster } from "@/components/ui/sonner";

import "./App.css";

function App() {
  return (
    <QueryClientProvider client={queryClient}>
      <AuthProvider>
        <RoleProvider>
          <BrowserRouter>
            <Routes>
              {/* Public / auth pages */}
              <Route path="/" element={<StationRedirect><StaffLoginPage /></StationRedirect>} />
              {/* Faculty PIN mode on the Master PC: outside the staff shell and its login check */}
              <Route path="/pin-station" element={<PinStationPage />} />

              {/* Staff app shell (sidebar + topbar) — requires a real logged-in session */}
              <Route
                element={
                  <RequireAuth>
                    <AppLayout />
                  </RequireAuth>
                }
              >
                <Route path="/dashboard" element={<DashboardPage />} />
                <Route path="/workstation" element={<WorkstationsPage />} />
                <Route path="/courses" element={<CoursesPage />} />
                <Route path="/courses/:sectionId" element={<CourseDetailPage />} />
                <Route path="/at-risk" element={<AtRiskPage />} />
                <Route path="/faculty-progress" element={<FacultyProgressPage />} />
                <Route path="/schedule" element={<SchedulePage />} />
                <Route path="/audit-log" element={<AuditLogPage />} />
                <Route path="/compliance-report" element={<ComplianceReportPage />} />
                <Route path="/imports" element={<ImportsPage />} />
                <Route path="/confirm-session" element={<ConfirmSessionsPage />} />
                <Route path="/attendance-report" element={<AttendanceReportsPage />} />
                <Route path="/class-status" element={<ClassStatusPage />} />
                <Route path="/weekly-report" element={<WeeklyReportPage />} />
                <Route path="/official-forms" element={<OfficialFormsPage />} />
                <Route path="/academic-years" element={<AcademicYearsPage />} />
                <Route path="/laboratories" element={<LaboratoriesPage />} />
                <Route path="/make-up-classes" element={<MakeUpClassesPage />} />
                <Route path="/lab-reassignments" element={<LabReassignmentsPage />} />
                <Route path="/email-reminders" element={<EmailRemindersPage />} />
                <Route path="/users" element={<UsersPage />} />
                <Route path="/settings" element={<SettingsPage />} />
              </Route>

              <Route path="*" element={<NotFound />} />
            </Routes>
            <Toaster />
          </BrowserRouter>
        </RoleProvider>
      </AuthProvider>
    </QueryClientProvider>
  );
}

export default App;
