const BRIDGE_BASE = "http://127.0.0.1:47832";
const statusEl = document.getElementById("bridgeStatus");
const toggleEl = document.getElementById("toggleCapture");
const focusBtn = document.getElementById("focusAppBtn");

chrome.storage.local.get({ enabled: true }, (res) => {
  toggleEl.checked = res.enabled !== false;
});

toggleEl.addEventListener("change", () => {
  chrome.storage.local.set({ enabled: toggleEl.checked });
});

focusBtn.addEventListener("click", async () => {
  try {
    await fetch(`${BRIDGE_BASE}/focus`, { method: "POST" });
  } catch (_) {}
});

async function checkBridge() {
  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), 1200);
  try {
    const resp = await fetch(`${BRIDGE_BASE}/ping`, { signal: controller.signal });
    if (resp.ok) {
      statusEl.textContent = "● Parallels Masaüstü Uygulaması Bağlı";
      statusEl.className = "status online";
      return;
    }
  } catch (_) {
  } finally {
    clearTimeout(timer);
  }
  statusEl.textContent = "● Parallels Kapalı (Parallels.exe'yi çalıştırın)";
  statusEl.className = "status offline";
}

checkBridge();
