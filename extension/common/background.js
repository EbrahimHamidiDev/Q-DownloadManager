// QDM browser integration — works in Chrome, Edge (MV3 service worker) and Firefox (MV3 background script)
const api = globalThis.browser ?? globalThis.chrome;
// QDM picks the first free port in 9614-9623; find it once and remember it.
const PORTS = Array.from({ length: 10 }, (_, i) => 9614 + i);
let BRIDGE = "http://127.0.0.1:9614";
async function locate() {
  for (const p of PORTS) {
    try {
      const ctl = new AbortController(); const t = setTimeout(() => ctl.abort(), 600);
      const r = await fetch(`http://127.0.0.1:${p}/ping`, { cache: "no-store", signal: ctl.signal, headers: hdrs() });
      clearTimeout(t);
      const j = await r.json();
      if (j && j.ok && j.app === "QDM") { BRIDGE = `http://127.0.0.1:${p}`; return j; }
    } catch { /* next */ }
  }
  return null;
}
const SKIP_TTL = 15000;

// ------------------------------------------------------------------ pairing
// QDM only accepts requests that carry a token it issued. The first time we meet QDM we ask for one;
// QDM shows the user an "allow this browser?" dialog and returns the token only if they agree.
let TOKEN = null;
let pairingAt = 0;
async function loadToken() {
  if (TOKEN) return TOKEN;
  try { TOKEN = (await api.storage.local.get("qdmToken")).qdmToken || null; } catch { TOKEN = null; }
  return TOKEN;
}
async function pair() {
  if (Date.now() - pairingAt < 60000) return false;   // never nag: at most one request a minute
  pairingAt = Date.now();
  try {
    const r = await fetch(BRIDGE + "/pair", { method: "POST", headers: { "X-QDM-Token": (await loadToken()) || "" } });
    if (!r.ok) return false;
    const j = await r.json();
    if (j && j.ok && j.token) { TOKEN = j.token; await api.storage.local.set({ qdmToken: j.token }); return true; }
  } catch {}
  return false;
}
function hdrs(extra = {}) { return TOKEN ? { ...extra, "X-QDM-Token": TOKEN } : extra; }

let settings = { enabled: true, extensions: "", exceptions: [], minSizeKB: 0, videoButton: true, lang: "fa" };
let alive = false;
let localOff = false;              // user paused capturing from the popup
let lastPing = 0;
const skipUrls = new Map();          // urls we handed back to the browser on purpose
const media = new Map();             // tabId -> [{url, type, size}]

// ------------------------------------------------------------------ bridge
async function ping(force = false) {
  if (!force && Date.now() - lastPing < 10000) return alive;
  lastPing = Date.now();
  let j = null;
  await loadToken();
  try {
    const r = await fetch(BRIDGE + "/ping", { cache: "no-store", headers: hdrs() });
    j = await r.json();
    if (!(j && j.ok && j.app === "QDM")) j = null;
  } catch { j = null; }
  if (!j) j = await locate();
  if (j && j.paired === false) {
    if (await pair()) {
      try { const r2 = await fetch(BRIDGE + "/ping", { cache: "no-store", headers: hdrs() }); j = await r2.json(); } catch { j = null; }
    }
    if (!j || j.paired === false) { alive = false; return false; }
  }
  alive = !!j;
  if (j) settings = { ...settings, ...j };
  api.action.setBadgeBackgroundColor?.({ color: alive ? "#6C7BFF" : "#888888" });
  return alive;
}

async function post(path, body) {
  await loadToken();
  let r = await fetch(BRIDGE + path, { method: "POST", headers: hdrs({ "Content-Type": "application/json" }), body: JSON.stringify(body) });
  if (r.status === 401 && await pair())
    r = await fetch(BRIDGE + path, { method: "POST", headers: hdrs({ "Content-Type": "application/json" }), body: JSON.stringify(body) });
  if (!r.ok) throw new Error("bridge " + r.status);
  return r.json();
}

async function cookiesFor(url) {
  try {
    const list = await api.cookies.getAll({ url });
    return list.map(c => `${c.name}=${c.value}`).join("; ");
  } catch { return ""; }
}

// ------------------------------------------------------------------ helpers
function extOf(url, filename) {
  const name = (filename || "").split(/[\\/]/).pop() || new URL(url).pathname.split("/").pop() || "";
  const m = /\.([a-z0-9]{1,8})$/i.exec(name);
  return m ? m[1].toLowerCase() : "";
}

function wildcard(text, pattern) {
  const rx = new RegExp("^" + pattern.trim().replace(/[.+^${}()|[\]\\]/g, "\\$&").replace(/\*/g, ".*").replace(/\?/g, ".") + "$", "i");
  return rx.test(text);
}

function matchesType(ext) {
  if (!ext) return false;
  return (settings.extensions || "").split(/[\s,;]+/).filter(Boolean).some(p => wildcard(ext, p.replace(/^\./, "")));
}

function isException(url) {
  try {
    const host = new URL(url).hostname;
    return (settings.exceptions || []).some(p => wildcard(host, p) || wildcard(url, p));
  } catch { return false; }
}

// ------------------------------------------------------------------ capture browser downloads
api.downloads.onCreated.addListener(async (item) => {
  const url = item.finalUrl || item.url;
  if (!url || !/^(https?|ftp):/i.test(url)) return;
  const sk = skipUrls.get(url);
  if (sk && Date.now() - sk < SKIP_TTL) { skipUrls.delete(url); return; }
  if (!(await ping())) return;
  if (!settings.enabled || localOff || isException(url) || isException(item.referrer || "")) return;
  const ext = extOf(url, item.filename);
  const size = item.totalBytes > 0 ? item.totalBytes : (item.fileSize || 0);
  if (!matchesType(ext)) return;
  if (settings.minSizeKB > 0 && size > 0 && size < settings.minSizeKB * 1024) return;

  try { await api.downloads.cancel(item.id); } catch {}
  try { await api.downloads.erase({ id: item.id }); } catch {}
  try {
    await post("/download", {
      url,
      filename: (item.filename || "").split(/[\\/]/).pop(),
      referer: item.referrer || "",
      cookies: await cookiesFor(url),
      userAgent: navigator.userAgent,
      fileSize: size,
      mime: item.mime || ""
    });
  } catch {
    // QDM went away — give the download back to the browser
    skipUrls.set(url, Date.now());
    api.downloads.download({ url });
  }
});

// ------------------------------------------------------------------ media sniffing (for the video button / popup)
const MEDIA_RX = /^(video\/|audio\/)|mpegurl|dash\+xml|application\/vnd\.apple/i;
api.webRequest.onHeadersReceived.addListener((d) => {
  if (d.tabId < 0) return;
  const h = (d.responseHeaders || []).reduce((a, x) => (a[x.name.toLowerCase()] = x.value, a), {});
  const type = h["content-type"] || "";
  if (!MEDIA_RX.test(type) && !/\.(m3u8|mpd)(\?|$)/i.test(d.url)) return;
  const size = parseInt(h["content-length"] || "0", 10);
  if (/^video\/|^audio\//i.test(type) && size > 0 && size < 300 * 1024) return; // tiny chunks / ads
  const list = media.get(d.tabId) || [];
  const base = d.url.split("?")[0];
  if (!list.some(m => m.url.split("?")[0] === base)) {
    list.push({ url: d.url, type, size });
    if (list.length > 30) list.shift();
    media.set(d.tabId, list);
    api.action.setBadgeText?.({ tabId: d.tabId, text: String(list.length) });
  }
}, { urls: ["<all_urls>"], types: ["media", "xmlhttprequest", "other"] }, ["responseHeaders"]);

api.tabs.onRemoved.addListener(id => media.delete(id));
api.tabs.onUpdated.addListener((id, info) => { if (info.status === "loading" && info.url) { media.delete(id); api.action.setBadgeText?.({ tabId: id, text: "" }); } });

async function sendVideo(tab, src) {
  const list = media.get(tab.id) || [];
  const direct = src && /^https?:/i.test(src) ? src : (list.length ? list[list.length - 1].url : "");
  try {
    await post("/video", { pageUrl: tab.url, url: direct, title: tab.title, referer: tab.url, cookies: await cookiesFor(tab.url), userAgent: navigator.userAgent });
    return true;
  } catch { return false; }
}

// ------------------------------------------------------------------ context menus
function t(en, fa) { return settings.lang === "en" ? en : fa; }
function buildMenus() {
  api.contextMenus.removeAll(() => {
    api.contextMenus.create({ id: "qdm-link", title: t("Download with QDM", "دانلود با QDM"), contexts: ["link"] });
    api.contextMenus.create({ id: "qdm-media", title: t("Download this video with QDM", "دانلود این ویدیو با QDM"), contexts: ["video", "audio"] });
    api.contextMenus.create({ id: "qdm-all", title: t("Download all links with QDM", "دانلود همه‌ی لینک‌ها با QDM"), contexts: ["page", "selection"] });
    api.contextMenus.create({ id: "qdm-page-video", title: t("Download video from this page", "دانلود ویدیوی این صفحه"), contexts: ["page"] });
  });
}

api.contextMenus.onClicked.addListener(async (info, tab) => {
  if (info.menuItemId === "qdm-link") {
    await post("/download", { url: info.linkUrl, referer: tab.url, cookies: await cookiesFor(info.linkUrl), userAgent: navigator.userAgent }).catch(() => {});
  } else if (info.menuItemId === "qdm-media") {
    await sendVideo(tab, info.srcUrl);
  } else if (info.menuItemId === "qdm-page-video") {
    await sendVideo(tab, "");
  } else if (info.menuItemId === "qdm-all") {
    const links = await api.tabs.sendMessage(tab.id, { type: "collectLinks", selectionOnly: !!info.selectionText }).catch(() => null);
    if (links?.length) await post("/links", { pageUrl: tab.url, referer: tab.url, cookies: await cookiesFor(tab.url), links }).catch(() => {});
  }
});

// ------------------------------------------------------------------ messages from content script / popup
api.runtime.onMessage.addListener((msg, sender, sendResponse) => {
  (async () => {
    if (msg.type === "settings") { await ping(); sendResponse({ ...settings, alive, localOff }); }
    else if (msg.type === "video") { sendResponse({ ok: await sendVideo(sender.tab || msg.tab, msg.src) }); }
    else if (msg.type === "media") { sendResponse(media.get(msg.tabId) || []); }
    else if (msg.type === "downloadUrl") {
      const ok = await post("/download", { url: msg.url, referer: msg.referer || "", cookies: await cookiesFor(msg.url), userAgent: navigator.userAgent }).then(() => true).catch(() => false);
      sendResponse({ ok });
    }
    else if (msg.type === "toggle") { localOff = !localOff; sendResponse({ ...settings, alive, localOff }); }
    else sendResponse(null);
  })();
  return true;
});

api.runtime.onInstalled.addListener(() => { ping(true).then(buildMenus); });
api.runtime.onStartup?.addListener(() => { ping(true).then(buildMenus); });
api.alarms?.create("qdm-ping", { periodInMinutes: 0.5 });
api.alarms?.onAlarm.addListener(() => ping(true));
ping(true).then(buildMenus);
