import { apiRequest } from "./client";
import type { Role } from "./auth";

export interface UserListItem {
  id: string;
  fullName: string;
  schoolId: string;
  email: string | null;
  role: Role;
  isActive: boolean;
  lastActive: string | null;
}

export interface UserPage {
  items: UserListItem[];
  total: number;          // accounts matching the filters, across all pages
  page: number;
  pageSize: number;
  allAccounts: number;
  activeAccounts: number;
  roleCounts: Record<string, number>;   // with the search and status applied; "All" is their sum
  statusCounts: { all: number; active: number; disabled: number }; // with the search and role applied
}

/** One page of accounts, filtered and sorted on the server. */
export function getUsers(params: { page: number; pageSize: number; role?: Role | "All"; status?: "all" | "active" | "disabled"; search?: string }) {
  const q = new URLSearchParams({ page: String(params.page), pageSize: String(params.pageSize) });
  if (params.role && params.role !== "All") q.set("role", params.role);
  if (params.status && params.status !== "all") q.set("status", params.status);
  if (params.search?.trim()) q.set("search", params.search.trim());
  return apiRequest<UserPage>(`/api/users?${q}`);
}

export function updateUserStatus(id: string, isActive: boolean) {
  return apiRequest<{ id: string; isActive: boolean }>(`/api/users/${id}/status`, {
    method: "PATCH",
    body: { isActive },
  });
}

export interface CreateUserPayload {
  firstName: string;
  middleName?: string;
  lastName: string;
  schoolId: string;
  email: string;
  password: string;
  role: Role;
  pin?: string; // Faculty only
}

/**
 * Creates a new account as an Administrator action. Deliberately does NOT use the
 * register() helper in api/auth.ts — that helper calls setToken() on success (correct
 * for a person registering themselves), which here would silently overwrite the acting
 * Administrator's own session with the new user's token, logging the admin out.
 */
export function adminCreateUser(payload: CreateUserPayload) {
  return apiRequest<{ userId: string; fullName: string; schoolId: string }>("/api/auth/register", {
    method: "POST",
    body: payload,
  });
}
/** Administrator: sets a new PIN for a faculty member who forgot theirs, and clears any PIN lockout. */
export function resetUserPin(id: string, pin: string) {
  return apiRequest<void>(`/api/users/${id}/pin`, { method: "POST", body: { pin } });
}
