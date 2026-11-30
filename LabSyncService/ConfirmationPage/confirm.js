const byId = (id) => document.getElementById(id);
const login = byId("login");
const classes = byId("classes");
const classSelect = byId("class-select");
const confirmation = byId("confirmation");
const facultySelect = byId("faculty");
const message = byId("message");
const classDetail = byId("class-detail");
const messageDurations = { success: 5000, error: 8000, warning: 7000, info: 5000 };
let messageTimer;
let messageDuration;
let schedule;

function startMessageTimer() {
  clearTimeout(messageTimer);
  if (!message.hidden && messageDuration && !message.matches(":hover, :focus-within"))
    messageTimer = setTimeout(() => showMessage(""), messageDuration);
}

function showMessage(text, type = "info", persistent = false) {
  message.hidden = !text;
  message.dataset.type = type;
  byId("message-text").textContent = text;
  byId("notification-status").textContent = text;
  messageDuration = persistent ? 0 : messageDurations[type];
  startMessageTimer();
}

byId("dismiss-message").addEventListener("click", () => showMessage(""));
message.addEventListener("pointerenter", startMessageTimer);
message.addEventListener("pointerleave", startMessageTimer);
message.addEventListener("focusin", startMessageTimer);
message.addEventListener("focusout", () => setTimeout(startMessageTimer, 0));

function showLogin() {
  classes.hidden = true;
  login.hidden = false;
}

async function api(action, data) {
  const headers = { "X-LabTrack-Offline": "1" };
  const options = { headers };
  if (data !== undefined) {
    headers["Content-Type"] = "application/json";
    options.method = "POST";
    options.body = JSON.stringify(data);
  }
  const res = await fetch("/confirm/api/" + action, options);
  const result = await res.json().catch(() => null);
  if (res.ok) return { status: res.status, result };

  if (res.status === 409 && result?.dashboardUrl) {
    login.hidden = true;
    classes.hidden = true;
    const link = byId("dashboard");
    link.href = result.dashboardUrl;
    link.hidden = false;
  } else if (res.status === 401 && action !== "login" && !result) {
    showLogin();
  }

  const detail = typeof result === "string" ? result : result?.message;
  if (action === "classes" && res.status === 401) return { status: 401 };
  const error = new Error(detail || (res.status === 429 ? "Too many requests. Wait a minute and try again."
    : res.status === 401 ? "Sign in again to continue." : "The Master PC could not complete this request."));
  error.status = res.status;
  throw error;
}

function renderClass() {
  const selected = schedule?.classes.find((entry) => String(entry.sectionId) === classSelect.value);
  facultySelect.replaceChildren(new Option("Select faculty member", ""));
  byId("pin").value = "";
  let detail = "";
  if (selected) {
    if (selected.queued) detail = "Confirmed offline — will be sent when the server is back.";
    else if (selected.confirmed) detail = "Faculty confirmation was already recorded on the server.";
    else if (!selected.faculty) detail = "The assigned faculty member has no PIN available on this Master PC.";
  }
  const canConfirm = !!selected?.faculty && !selected.queued && !selected.confirmed;
  if (canConfirm) facultySelect.add(new Option(selected.faculty.fullName, selected.faculty.id));
  classDetail.textContent = detail;
  if (detail) classDetail.dataset.state = selected.queued || selected.confirmed ? "success" : "warning";
  else delete classDetail.dataset.state;
  byId("faculty-fields").hidden = !canConfirm;
  facultySelect.disabled = !canConfirm;
  byId("pin").disabled = !canConfirm;
}

async function loadClasses() {
  const { status, result } = await api("classes");
  if (status === 401) return;
  schedule = result;
  byId("description").textContent = result.roomCode + " · " + result.date;
  byId("staff").textContent = result.fullName;
  const previousSelection = classSelect.value;
  classSelect.replaceChildren(new Option(result.classes.length ? "Select class" : "No classes scheduled today", ""));
  for (const entry of result.classes) {
    const logins = entry.offlineLogins === 1 ? "queued offline login" : "queued offline logins";
    const label = entry.sectionCode + " · " + entry.subjectCode + " " + entry.subjectTitle
      + " (" + entry.offlineLogins + " " + logins + ")";
    classSelect.add(new Option(label, entry.sectionId));
  }
  if (result.classes.some((entry) => String(entry.sectionId) === previousSelection)) classSelect.value = previousSelection;
  renderClass();
  login.hidden = true;
  classes.hidden = false;
}

async function run(button, action) {
  if (button) button.disabled = true;
  showMessage("");
  try { await action(); }
  catch (error) {
    const type = error.status === 409 ? "info" : [423, 429].includes(error.status) ? "warning" : "error";
    showMessage(error.message, type, !button);
  }
  finally { if (button) button.disabled = false; }
}

login.addEventListener("submit", (event) => {
  event.preventDefault();
  run(event.submitter, async () => {
    const password = byId("password").value;
    byId("password").value = "";
    await api("login", { identifier: byId("identifier").value, password });
    await loadClasses();
  });
});

confirmation.addEventListener("submit", (event) => {
  event.preventDefault();
  run(event.submitter, async () => {
    const pin = byId("pin").value;
    byId("pin").value = "";
    const sectionId = Number(classSelect.value);
    await api("faculty", { sectionId, sessionDate: schedule.date, facultyId: facultySelect.value, pin });
    schedule.classes.find((entry) => entry.sectionId === sectionId).queued = true;
    renderClass();
    showMessage("Faculty confirmation saved offline.", "success");
  });
});

classSelect.addEventListener("change", () => {
  showMessage("");
  renderClass();
});

byId("sign-out").addEventListener("click", (event) => run(event.currentTarget, async () => {
  await api("logout", {});
  schedule = undefined;
  classSelect.replaceChildren();
  facultySelect.replaceChildren();
  byId("staff").textContent = "";
  classDetail.textContent = "";
  delete classDetail.dataset.state;
  byId("pin").value = "";
  byId("description").textContent = "Sign in with your lab assistant account to open today’s classes.";
  showLogin();
}));

run(null, loadClasses);
