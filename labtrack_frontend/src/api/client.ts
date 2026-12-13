// Base URL for the LabTrack ASP.NET Core API. Override via a .env.local file:
//   VITE_API_URL=https://localhost:7173
// (adjust the port to whatever your backend's launchSettings.json/console shows).
const API_BASE_URL = import.meta.env.VITE_API_URL ?? "https://localhost:7173";

const TOKEN_STORAGE_KEY = "labtrack_token";

export function getToken(): string | null {
  return localStorage.getItem(TOKEN_STORAGE_KEY);
}

export function setToken(token: string | null) {
  if (token) localStorage.setItem(TOKEN_STORAGE_KEY, token);
  else localStorage.removeItem(TOKEN_STORAGE_KEY);
}

export class ApiError extends Error {
  status: number;
  constructor(status: number, message: string) {
    super(message);
    this.status = status;
    this.name = "ApiError";
  }
}

type RequestOptions = {
  method?: "GET" | "POST" | "PUT" | "PATCH" | "DELETE";
  body?: unknown;
  /** Skip attaching the Authorization header (only needed for login/register). */
  skipAuth?: boolean;
  keepSessionOn401?: boolean;
};

/**
 * Core request helper. Throws ApiError on any non-2xx response, so callers can
 * try/catch or let react-query surface the error.
 */
export async function apiRequest<T>(path: string, options: RequestOptions = {}): Promise<T> {
  const { method = "GET", body, skipAuth = false, keepSessionOn401 = false } = options;

  // File uploads send FormData; the browser sets the multipart Content-Type itself.
  const isForm = body instanceof FormData;
  const headers: Record<string, string> = isForm ? {} : { "Content-Type": "application/json" };

  if (!skipAuth) {
    const token = getToken();
    if (token) headers["Authorization"] = `Bearer ${token}`;
  }

  let response: Response;
  try {
    response = await fetch(`${API_BASE_URL}${path}`, {
      method,
      headers,
      body: body === undefined ? undefined : isForm ? (body as FormData) : JSON.stringify(body),
    });
  } catch {
    // fetch only throws when no answer came back at all: the Server is off, unreachable or its address changed.
    throw new ApiError(0, CONNECTION_LOST);
  }

  if (response.status === 401 && !keepSessionOn401) {
    // Token missing/expired/invalid — clear it so the app falls back to the login screen.
    setToken(null);
  }

  if (!response.ok) {
    let message = describeStatus(response.status);
    try {
      const errorBody = await response.json();
      const text = typeof errorBody === "string" ? errorBody : errorBody.message ?? errorBody.title;
      // A crash inside the Server is described in plain words rather than with its technical title.
      if (typeof text === "string" && text.trim() && response.status < 500) message = text;
    } catch {
      // response had no JSON body — keep the plain-language message
    }
    throw new ApiError(response.status, message);
  }

  if (response.status === 204) return undefined as T; // No Content

  return (await response.json()) as T;
}

const CONNECTION_LOST =
  "Can't connect to the LabTrack Server. Check that this computer is on the same Wi-Fi or network as the Server and that the Server is on, then try again.";

/** For an error answer that carried no message of its own. */
function describeStatus(status: number): string {
  if (status === 401) return "Your session has ended. Please sign in again.";
  if (status === 403) return "Your account isn't allowed to do this.";
  if (status === 404) return "That record or page could not be found. It may have been removed.";
  if (status === 409) return "This conflicts with something already saved. Refresh the page and try again.";
  if (status === 413) return "The file is too large to upload.";
  if (status === 429) return "Too many attempts. Please wait a minute and try again.";
  if (status === 502 || status === 503 || status === 504)
    return "The LabTrack Server is starting up or not answering. Please wait a moment and try again.";
  if (status >= 500) return "The LabTrack Server had a problem and could not finish this. Please try again. If it keeps happening, tell the system administrator.";
  return "The request could not be completed. Check what you entered and try again.";
}

export { API_BASE_URL };