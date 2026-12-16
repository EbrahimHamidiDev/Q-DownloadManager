// QDM content script: floating "Download with QDM" button on videos + link collector
(() => {
  const api = globalThis.browser ?? globalThis.chrome;
  if (window.__qdmLoaded) return; window.__qdmLoaded = true;
  let cfg = { videoButton: true, lang: "fa", alive: false };
  const label = () => cfg.lang === "en" ? "Download with QDM" : "دانلود با QDM";

  // shadow-DOM button so page CSS can never break it
  const host = document.createElement("qdm-video-button");
  host.style.cssText = "all:initial;position:fixed;z-index:2147483647;display:none;top:0;left:0";
  const root = host.attachShadow({ mode: "closed" });
  root.innerHTML = `<style>
    .b{display:flex;align-items:center;gap:7px;padding:7px 12px 7px 10px;border-radius:10px;cursor:pointer;
       font:600 12.5px Vazirmatn,Tahoma,Segoe UI,sans-serif;color:#fff;background:linear-gradient(90deg,#6C7BFF,#A35CFF);
       box-shadow:0 6px 18px rgba(0,0,0,.35);user-select:none;transition:transform .12s,opacity .12s;opacity:.94;direction:ltr}
    .b:hover{transform:translateY(-1px);opacity:1}.q{width:18px;height:18px;border-radius:6px;background:rgba(255,255,255,.22);
       display:flex;align-items:center;justify-content:center;font:900 12px Arial}.x{margin-left:4px;opacity:.7;font:400 12px Arial;padding:0 2px}
  </style><div class="b"><span class="q">Q</span><span class="t"></span><span class="x" title="hide">✕</span></div>`;
  const btn = root.querySelector(".b"), txt = root.querySelector(".t");
  let current = null, hidden = new WeakSet(), hideTimer = null;

  function place(v) {
    const r = v.getBoundingClientRect();
    if (r.width < 200 || r.height < 110 || r.bottom < 0 || r.top > innerHeight) { host.style.display = "none"; return; }
    host.style.top = Math.max(4, r.top + 10) + "px";
    host.style.left = Math.max(4, r.right - 190) + "px";
    host.style.display = "block";
  }

  function onOver(e) {
    if (!cfg.videoButton) return;
    const v = e.target.closest ? (e.target.tagName === "VIDEO" ? e.target : null) : null;
    const vid = v || [...document.querySelectorAll("video")].find(x => { const r = x.getBoundingClientRect(); return e.clientX >= r.left && e.clientX <= r.right && e.clientY >= r.top && e.clientY <= r.bottom; });
    if (vid && !hidden.has(vid)) { current = vid; txt.textContent = label(); place(vid); clearTimeout(hideTimer); }
    else if (!host.matches(":hover")) { clearTimeout(hideTimer); hideTimer = setTimeout(() => { if (!host.matches(":hover")) host.style.display = "none"; }, 1200); }
  }

  btn.addEventListener("click", async (e) => {
    e.stopPropagation(); e.preventDefault();
    if (e.target.classList.contains("x")) { if (current) hidden.add(current); host.style.display = "none"; return; }
    const src = current ? (current.currentSrc || current.src || "") : "";
    txt.textContent = "…";
    const r = await api.runtime.sendMessage({ type: "video", src: /^blob:/.test(src) ? "" : src }).catch(() => null);
    txt.textContent = r?.ok ? "✓" : (cfg.lang === "en" ? "QDM is not running" : "QDM اجرا نیست");
    setTimeout(() => { txt.textContent = label(); }, 1800);
  });

  api.runtime.sendMessage({ type: "settings" }).then(s => {
    if (s) cfg = s;
    if (cfg.videoButton) {
      (document.body || document.documentElement).appendChild(host);
      document.addEventListener("mousemove", onOver, { passive: true, capture: true });
      addEventListener("scroll", () => { if (current && host.style.display !== "none") place(current); }, { passive: true });
    }
  }).catch(() => {});

  // links for "Download all links with QDM" / Grabber
  api.runtime.onMessage.addListener((msg, _s, send) => {
    if (msg.type !== "collectLinks") return;
    let scope = document;
    const sel = getSelection();
    const out = new Map();
    const add = (u, t) => { try { const a = new URL(u, location.href); if (/^(https?|ftp):$/.test(a.protocol) && !out.has(a.href)) out.set(a.href, { url: a.href, text: (t || "").trim().slice(0, 200) }); } catch {} };
    const nodes = [...scope.querySelectorAll("a[href], img[src], video[src], source[src], audio[src]")];
    for (const n of nodes) {
      if (msg.selectionOnly && sel && sel.rangeCount && !sel.containsNode(n, true)) continue;
      add(n.href || n.src, n.textContent || n.alt);
    }
    send([...out.values()]);
    return true;
  });
})();
