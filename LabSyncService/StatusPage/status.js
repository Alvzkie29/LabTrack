// The Master PC's own status page. It only reads /status/data; nothing here changes anything.
const $ = id => document.getElementById(id);

function ago(minutes) {
  if (minutes === null || minutes === undefined) return "No update received yet";
  if (minutes < 1) return "Less than a minute ago";
  if (minutes < 60) return `${minutes} minute${minutes === 1 ? "" : "s"} ago`;
  const hours = Math.floor(minutes / 60);
  return `${hours} hour${hours === 1 ? "" : "s"} ago`;
}

function show(data) {
  const lab = data.roomCode || `Laboratory ${data.labId}`;
  const online = data.serverReachable;

  $("mascot").src = online ? "/status/master-ok.png" : "/status/master-unreachable.png";
  $("heading").textContent = online ? `Hi! This is the Master PC for ${lab}` : "I can't reach the main server right now";
  $("message").textContent = online
    ? "I keep this laboratory's attendance working when the main server can't be reached. Everything is connected. There is no dashboard here."
    : "Student logins still work here, and I'll send the attendance when the server is back.";

  $("laboratory").textContent = lab;
  $("server").textContent = online ? "Connected" : "Not reachable";
  $("server").className = online ? "ok" : "down";
  $("updated").textContent = ago(data.snapshotAgeMinutes);
  $("students").textContent = data.students;
  $("queued").textContent = data.queuedRecords;
  $("confirmations").textContent = data.queuedConfirmations;
  $("confirmations-row").hidden = !data.offlineConfirmation;
  $("facts").hidden = false;

  $("dashboard").href = data.serverUrl;
  $("dashboard").hidden = !online;
  $("confirm").hidden = online || !data.offlineConfirmation;

  const problem = online ? "" : data.problem
    || "The Server is not answering. Check that it is on and on the same Wi-Fi or network as this Master PC.";
  const freshness = data.snapshotAgeMinutes === null
    ? "This Master PC has not received its first update yet, so offline logins are not available."
    : data.snapshotExpired
      ? "The offline list has expired. Offline logins start working again after the next update from the server."
      : "";
  const note = [problem, freshness].filter(Boolean).join(" ");
  $("note").textContent = note;
  $("note").hidden = !note;
}

async function refresh() {
  try {
    const response = await fetch("/status/data", { cache: "no-store" });
    if (response.ok) show(await response.json());
  } catch {
    // The service itself is restarting; the next attempt will show the current state.
  }
}

refresh();
setInterval(refresh, 10000);
