const storageKey = "labtrack.masterStatusUrl";
const form = document.getElementById("master-address");
const address = document.getElementById("master-host");
const changeButton = document.getElementById("change-master");
let savedAddress = "";

function masterStatusUrl(value) {
  const input = value.trim();
  if (!input || /[\s\\]/.test(input)) return "";
  try {
    const url = new URL(input.includes("://") ? input : "https://" + input);
    if (url.protocol !== "https:" || url.username || url.password ||
        url.pathname !== "/" || url.search || url.hash) return "";
    const authority = input.replace(/^https:\/\//i, "").replace(/\/$/, "");
    if (!url.port && !/:\d+$/.test(authority)) url.port = "5080";
    return url.href;
  } catch {
    return "";
  }
}

try {
  savedAddress = masterStatusUrl(localStorage.getItem(storageKey) ?? "");
} catch {
  // The address can still be entered if this browser blocks local storage.
}
changeButton.hidden = !savedAddress;

function showAddressForm() {
  form.hidden = false;
  address.value = savedAddress;
  address.setCustomValidity("");
  address.focus();
}

document.getElementById("open-master").addEventListener("click", () => {
  if (savedAddress) window.location.assign(savedAddress);
  else showAddressForm();
});
changeButton.addEventListener("click", showAddressForm);
address.addEventListener("input", () => address.setCustomValidity(""));

form.addEventListener("submit", (event) => {
  event.preventDefault();
  const url = masterStatusUrl(address.value);
  if (!url) {
    address.setCustomValidity("Enter a Master PC hostname, IP address, or HTTPS address without a path.");
    address.reportValidity();
    return;
  }
  try { localStorage.setItem(storageKey, url); } catch {
    // Opening the status page does not depend on saving the address.
  }
  window.location.assign(url);
});
