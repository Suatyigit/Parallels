const BRIDGE_BASE = "http://127.0.0.1:47832";
const handledDownloadIds = new Set();

chrome.runtime.onInstalled.addListener(() => {
  chrome.storage.local.get({ enabled: true }, (res) => {
    chrome.storage.local.set({ enabled: res.enabled !== false });
  });

  chrome.contextMenus.removeAll(() => {
    chrome.contextMenus.create({
      id: "parallels-download-link",
      title: "Parallels ile Hızlı İndir",
      contexts: ["link", "audio", "video", "image"]
    });
  });
});

chrome.contextMenus.onClicked.addListener(async (info, tab) => {
  if (info.menuItemId !== "parallels-download-link") return;
  const targetUrl = info.linkUrl || info.srcUrl;
  if (!isHttpUrl(targetUrl)) return;

  await sendToParallels({
    url: targetUrl,
    finalUrl: targetUrl,
    referrer: info.pageUrl || (tab && tab.url) || "",
    tabUrl: info.pageUrl || (tab && tab.url) || "",
    filename: "",
    mime: "",
    userAgent: navigator.userAgent || "",
    fileSize: -1
  });
});

chrome.downloads.onCreated.addListener(async (item) => {
  if (!item || typeof item.id !== "number") return;
  if (handledDownloadIds.has(item.id)) return;

  // Only intercept active, newly started HTTP/HTTPS downloads
  if (item.state && item.state !== "in_progress") return;
  const rawUrl = item.url || item.finalUrl || "";
  const finalUrl = item.finalUrl || item.url || "";
  if (!isHttpUrl(rawUrl) && !isHttpUrl(finalUrl)) return;

  const settings = await chrome.storage.local.get({ enabled: true });
  if (!settings.enabled) return;

  handledDownloadIds.add(item.id);
  setTimeout(() => handledDownloadIds.delete(item.id), 60000);

  let activeTabUrl = "";
  try {
    const tabs = await chrome.tabs.query({ active: true, lastFocusedWindow: true });
    if (tabs && tabs.length > 0 && isHttpUrl(tabs[0].url)) {
      activeTabUrl = tabs[0].url;
    }
  } catch (_) {}

  let baseFilename = "";
  if (item.filename) {
    const parts = item.filename.split(/[\\/]/);
    baseFilename = parts[parts.length - 1] || "";
  }

  const accepted = await sendToParallels({
    url: isHttpUrl(rawUrl) ? rawUrl : finalUrl,
    finalUrl: isHttpUrl(finalUrl) ? finalUrl : rawUrl,
    referrer: item.referrer || activeTabUrl || "",
    tabUrl: activeTabUrl || item.referrer || "",
    filename: baseFilename,
    mime: item.mime || "",
    userAgent: navigator.userAgent || "",
    fileSize: typeof item.totalBytes === "number" && item.totalBytes > 0 ? item.totalBytes : -1
  });

  if (accepted) {
    try {
      chrome.downloads.cancel(item.id, () => {
        void chrome.runtime.lastError;
        chrome.downloads.erase({ id: item.id }, () => {
          void chrome.runtime.lastError;
        });
      });
    } catch (_) {}
  }
});

function isHttpUrl(u) {
  if (!u || typeof u !== "string") return false;
  return /^https?:\/\//i.test(u.trim());
}

async function sendToParallels(payload) {
  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), 1600);
  try {
    const resp = await fetch(`${BRIDGE_BASE}/capture`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(payload),
      signal: controller.signal
    });
    if (!resp.ok) return false;
    const data = await resp.json();
    return Boolean(data && data.ok && data.accepted);
  } catch (_) {
    return false;
  } finally {
    clearTimeout(timer);
  }
}
