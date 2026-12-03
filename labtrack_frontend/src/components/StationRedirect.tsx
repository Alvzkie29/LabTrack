import type { ReactNode } from "react";
import { Navigate } from "react-router-dom";
import { isStationLocked } from "@/api/pinStation";

/** Sends a Master PC that is locked to Faculty PIN mode back to the PIN screen. */
export function StationRedirect({ children }: { children: ReactNode }) {
  if (isStationLocked()) return <Navigate to="/pin-station" replace />;
  return <>{children}</>;
}
