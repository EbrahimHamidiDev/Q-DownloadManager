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

let settings = { enabled: true, extensions: "", exceptions: [], minSizeKB: 0, videoButton: true, floatingPanel: true, videoSites: [], queues: [], lang: "fa" };
let panelOff = false;               // user hid the floating panel from the popup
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

// ------------------------------------------------------------------ media sniffing (floating panel / popup)
const MEDIA_RX = /^(video\/|audio\/)|mpegurl|dash\+xml|application\/vnd\.apple|application\/octet-stream/i;
function mediaKind(url, type) {
  if (/mpegurl|\.m3u8(\?|$)/i.test(type + " " + url)) return "hls";
  if (/dash\+xml|\.mpd(\?|$)/i.test(type + " " + url)) return "dash";
  if (/^audio\//i.test(type) || /\.(mp3|m4a|aac|ogg|opus|flac|wav|weba)(\?|$)/i.test(url)) return "audio";
  if (/^video\//i.test(type) || /\.(mp4|webm|mkv|mov|flv|m4v|ts|3gp)(\?|$)/i.test(url)) return "video";
  return null;
}
function qualityOf(url) {
  const m = /(?:^|[^0-9])(2160|1440|1080|720|540|480|360|240|144)p?(?:[^0-9]|$)/i.exec(url) || /[?&](?:height|h|res|quality)=(\d{3,4})/i.exec(url);
  return m ? m[1] + "p" : "";
}
function isVideoSite(url) {
  try { const h = new URL(url).hostname.toLowerCase(); return (settings.videoSites || []).some(v => h === v || h.endsWith("." + v)); } catch { return false; }
}
function notifyTab(tabId) {
  const list = media.get(tabId) || [];
  api.action.setBadgeText?.({ tabId, text: list.length ? String(list.length) : "" });
  api.tabs.sendMessage(tabId, { type: "mediaUpdate", list }).catch(() => {});
}
api.webRequest.onHeadersReceived.addListener((d) => {
  if (d.tabId < 0) return;
  const h = (d.responseHeaders || []).reduce((a, x) => (a[x.name.toLowerCase()] = x.value, a), {});
  const type = (h["content-type"] || "").toLowerCase();
  if (!MEDIA_RX.test(type) && !/\.(m3u8|mpd)(\?|$)/i.test(d.url)) return;
  const kind = mediaKind(d.url, type);
  if (!kind) return;
  let size = parseInt(h["content-length"] || "0", 10);
  const cr = /\/(\d+)$/.exec(h["content-range"] || ""); if (cr) size = parseInt(cr[1], 10);
  if ((kind === "video" || kind === "audio") && size > 0 && size < 300 * 1024) return; // ads, previews, segments
  if (/[?&](range|bytestart|rbuf)=/i.test(d.url) || /videoplayback/i.test(d.url) && /googlevideo/i.test(d.url)) return; // YouTube chunks: use the page itself
  const list = media.get(d.tabId) || [];
  const base = d.url.split("?")[0];
  const old = list.find(m => m.url.split("?")[0] === base);
  if (old) { if (size > old.size) old.size = size; return; }
  const name = decodeURIComponent(base.split("/").pop() || "") || kind;
  list.push({ url: d.url, type, kind, size, quality: qualityOf(d.url), name, at: Date.now() });
  if (list.length > 40) list.shift();
  media.set(d.tabId, list);
  notifyTab(d.tabId);
}, { urls: ["<all_urls>"], types: ["media", "xmlhttprequest", "other", "object"] }, ["responseHeaders"]);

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

async function sendLinks(tab, links, toQueue) {
  if (!links?.length) return false;
  const body = { pageUrl: tab.url, referer: tab.url, title: tab.title, cookies: await cookiesFor(tab.url), userAgent: navigator.userAgent, links };
  return post(toQueue ? "/queue" : "/links", body).then(() => true).catch(() => false);
}
async function sendOne(url, referer, toQueue, extra = {}) {
  if (/^magnet:/i.test(url)) return post("/torrent", { url }).then(() => true).catch(() => false);
  const body = { url, referer: referer || "", cookies: await cookiesFor(url), userAgent: navigator.userAgent, ...extra };
  if (toQueue) return post("/queue", { ...body, links: [{ url, text: extra.title || "" }] }).then(() => true).catch(() => false);
  if (isVideoSite(url)) return post("/video", { pageUrl: url, url, title: extra.title || "", referer: referer || url, cookies: body.cookies, userAgent: navigator.userAgent }).then(() => true).catch(() => false);
  return post("/download", body).then(() => true).catch(() => false);
}
async function collect(tab, selectionOnly, filter) {
  return await api.tabs.sendMessage(tab.id, { type: "collectLinks", selectionOnly, filter }).catch(() => null) || [];
}

// ------------------------------------------------------------------ context menus
function t(en, fa) { return settings.lang === "en" ? en : fa; }
function buildMenus() {
  api.contextMenus.removeAll(() => {
    const add = (id, title, contexts, parentId) => api.contextMenus.create({ id, title, contexts, ...(parentId ? { parentId } : {}) });
    add("qdm-link", t("Download with QDM", "دانلود با QDM"), ["link"]);
    add("qdm-link-queue", t("Add link to QDM queue", "افزودن لینک به صف QDM"), ["link"]);
    add("qdm-sel", t("Download selected links with QDM", "دانلود لینک‌های انتخاب‌شده با QDM"), ["selection"]);
    add("qdm-sel-queue", t("Add selected links to QDM queue", "افزودن لینک‌های انتخاب‌شده به صف QDM"), ["selection"]);
    add("qdm-media", t("Download this video / audio with QDM", "دانلود این ویدیو/صدا با QDM"), ["video", "audio"]);
    add("qdm-image", t("Download image with QDM", "دانلود تصویر با QDM"), ["image"]);
    add("qdm-page-video", t("Download video from this page", "دانلود ویدیوی این صفحه"), ["page"]);
    add("qdm-all", t("Download all links with QDM…", "دانلود همه‌ی لینک‌ها با QDM…"), ["page"]);
    add("qdm-all-media", t("Download all video and audio links…", "دانلود همه‌ی لینک‌های ویدیو و صدا…"), ["page"]);
  });
}

api.contextMenus.onClicked.addListener(async (info, tab) => {
  const id = info.menuItemId;
  if (id === "qdm-link") await sendOne(info.linkUrl, tab.url, false, { title: info.selectionText || "" });
  else if (id === "qdm-link-queue") await sendOne(info.linkUrl, tab.url, true);
  else if (id === "qdm-image") await sendOne(info.srcUrl, tab.url, false);
  else if (id === "qdm-media") await sendVideo(tab, info.srcUrl);
  else if (id === "qdm-page-video") await sendVideo(tab, "");
  else if (id === "qdm-sel" || id === "qdm-sel-queue") await sendLinks(tab, await collect(tab, true), id === "qdm-sel-queue");
  else if (id === "qdm-all") await sendLinks(tab, await collect(tab, false), false);
  else if (id === "qdm-all-media") await sendLinks(tab, await collect(tab, false, "media"), false);
});

// ------------------------------------------------------------------ messages from content script / popup
api.runtime.onMessage.addListener((msg, sender, sendResponse) => {
  (async () => {
    const tab = sender.tab || msg.tab;
    if (msg.type === "settings") { await ping(); sendResponse({ ...settings, alive, localOff, panelOff, videoSite: tab ? isVideoSite(tab.url) : false }); }
    else if (msg.type === "video") { sendResponse({ ok: await sendVideo(tab, msg.src) }); }
    else if (msg.type === "media") { sendResponse(media.get(msg.tabId ?? tab?.id) || []); }
    else if (msg.type === "downloadUrl") { sendResponse({ ok: await sendOne(msg.url, msg.referer || tab?.url || "", !!msg.queue, { title: msg.title || "" }) }); }
    else if (msg.type === "downloadMedia") {
      // a sniffed stream: HLS/DASH and video-site pages go through the video engine, plain files through the normal dialog
      const m = msg.item || {};
      let ok;
      if (msg.queue) ok = await sendOne(m.url, tab?.url, true, { title: tab?.title });
      else if (m.kind === "hls" || m.kind === "dash") ok = await post("/video", { pageUrl: tab?.url, url: m.url, title: tab?.title, referer: tab?.url, cookies: await cookiesFor(tab?.url || m.url), userAgent: navigator.userAgent }).then(() => true).catch(() => false);
      else ok = await post("/download", { url: m.url, referer: tab?.url || "", filename: m.name, fileSize: m.size || 0, mime: m.type || "", cookies: await cookiesFor(m.url), userAgent: navigator.userAgent }).then(() => true).catch(() => false);
      sendResponse({ ok });
    }
    else if (msg.type === "links") { sendResponse({ ok: await sendLinks(tab, msg.links, !!msg.queue) }); }
    else if (msg.type === "collect") { sendResponse(await collect(msg.tab, false, msg.filter)); }
    else if (msg.type === "magnet") { sendResponse({ ok: await post("/torrent", { url: msg.url }).then(() => true).catch(() => false) }); }
    else if (msg.type === "toggle") { localOff = !localOff; sendResponse({ ...settings, alive, localOff, panelOff }); }
    else if (msg.type === "togglePanel") {
      panelOff = !panelOff; await api.storage.local.set({ panelOff });
      const tabs = await api.tabs.query({}); for (const x of tabs) api.tabs.sendMessage(x.id, { type: "panelState", off: panelOff }).catch(() => {});
      sendResponse({ panelOff });
    }
    else sendResponse(null);
  })();
  return true;
});
api.storage.local.get("panelOff").then(v => { panelOff = !!v.panelOff; }).catch(() => {});

api.runtime.onInstalled.addListener(() => { ping(true).then(buildMenus); });
api.runtime.onStartup?.addListener(() => { ping(true).then(buildMenus); });
api.alarms?.create("qdm-ping", { periodInMinutes: 0.5 });
api.alarms?.onAlarm.addListener(() => ping(true));
ping(true).then(buildMenus);
