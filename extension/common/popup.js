const api = globalThis.browser ?? globalThis.chrome;
(async () => {
  const [tab] = await api.tabs.query({ active: true, currentWindow: true });
  const s = await api.runtime.sendMessage({ type: "settings" });
  const fa = (s?.lang || "fa") !== "en";
  document.dir = fa ? "rtl" : "ltr";
  const T = (en, f) => fa ? f : en;
  document.getElementById("state").textContent = s?.alive ? T("Connected to QDM", "متصل به QDM") : T("QDM is not running or this browser is not approved yet", "QDM اجرا نیست یا این مرورگر هنوز تأیید نشده");
  const tg = document.getElementById("toggle"); tg.checked = !s?.localOff;
  tg.onchange = () => api.runtime.sendMessage({ type: "toggle" });
  document.getElementById("mediaTitle").textContent = T("Media found on this page", "فایل‌های صوتی و تصویری این صفحه");
  document.getElementById("grab").textContent = T("Download video from this page", "دانلود ویدیوی این صفحه");
  document.getElementById("grab").onclick = async () => { await api.runtime.sendMessage({ type: "video", tab }); window.close(); };
  document.getElementById("add").onclick = async () => {
    const u = document.getElementById("url").value.trim(); if (!u) return;
    await api.runtime.sendMessage({ type: "downloadUrl", url: u, referer: tab.url }); window.close();
  };
  const list = await api.runtime.sendMessage({ type: "media", tabId: tab.id }) || [];
  const box = document.getElementById("list");
  if (!list.length) box.innerHTML = `<div class="empty">${T("Nothing yet — play the video first.", "هنوز چیزی نیست؛ اول ویدیو را پخش کنید.")}</div>`;
  for (const m of list.slice().reverse()) {
    const d = document.createElement("div"); d.className = "item";
    const name = decodeURIComponent(new URL(m.url).pathname.split("/").pop() || m.url);
    const size = m.size > 0 ? ` (${(m.size / 1048576).toFixed(1)} MB)` : "";
    d.innerHTML = `<i>▶</i><span></span>`; d.querySelector("span").textContent = (m.type.includes("mpegurl") ? "HLS • " : "") + name + size;
    d.onclick = async () => { await api.runtime.sendMessage({ type: "downloadUrl", url: m.url, referer: tab.url }); window.close(); };
    box.appendChild(d);
  }
})();
