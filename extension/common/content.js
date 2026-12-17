// QDM content script: "Download with QDM" button on videos, floating media panel, magnet links, link collector
(() => {
  const api = globalThis.browser ?? globalThis.chrome;
  if (window.__qdmLoaded) return; window.__qdmLoaded = true;
  const top = window === window.top;
  let cfg = { videoButton: true, floatingPanel: true, lang: "fa", alive: false, panelOff: false, videoSite: false };
  const fa = () => cfg.lang !== "en";
  const T = (en, f) => fa() ? f : en;
  const FONT = "Vazirmatn,Tahoma,'Segoe UI',sans-serif";

  // ======================================================== hover button on videos
  const host = document.createElement("qdm-video-button");
  host.style.cssText = "all:initial;position:fixed;z-index:2147483646;display:none;top:0;left:0";
  const root = host.attachShadow({ mode: "closed" });
  root.innerHTML = `<style>
    .b{display:flex;align-items:center;gap:7px;padding:7px 12px 7px 10px;border-radius:10px;cursor:pointer;
       font:600 12.5px ${FONT};color:#fff;background:linear-gradient(90deg,#6C7BFF,#A35CFF);
       box-shadow:0 6px 18px rgba(0,0,0,.35);user-select:none;transition:transform .12s,opacity .12s;opacity:.94;direction:ltr}
    .b:hover{transform:translateY(-1px);opacity:1}.q{width:18px;height:18px;border-radius:6px;background:rgba(255,255,255,.22);
       display:flex;align-items:center;justify-content:center;font:900 12px Arial}.x{margin-left:4px;opacity:.7;font:400 12px Arial;padding:0 2px}
  </style><div class="b"><span class="q">Q</span><span class="t"></span><span class="x" title="hide">✕</span></div>`;
  const btn = root.querySelector(".b"), txt = root.querySelector(".t");
  let current = null, hidden = new WeakSet(), hideTimer = null;
  const label = () => T("Download with QDM", "دانلود با QDM");

  function place(v) {
    const r = v.getBoundingClientRect();
    if (r.width < 200 || r.height < 110 || r.bottom < 0 || r.top > innerHeight) { host.style.display = "none"; return; }
    host.style.top = Math.max(4, r.top + 10) + "px";
    host.style.left = Math.max(4, r.right - 190) + "px";
    host.style.display = "block";
  }
  function onOver(e) {
    if (!cfg.videoButton) return;
    const v = e.target && e.target.tagName === "VIDEO" ? e.target : null;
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
    txt.textContent = r?.ok ? "✓" : T("QDM is not running", "QDM اجرا نیست");
    setTimeout(() => { txt.textContent = label(); }, 1800);
  });

  // ======================================================== floating media panel
  const ph = document.createElement("qdm-media-panel");
  ph.style.cssText = "all:initial;position:fixed;z-index:2147483647;bottom:18px;right:18px;display:none";
  const pr = ph.attachShadow({ mode: "closed" });
  pr.innerHTML = `<style>
    *{box-sizing:border-box}
    .bubble{width:46px;height:46px;border-radius:14px;background:linear-gradient(135deg,#6C7BFF,#A35CFF);color:#fff;display:flex;align-items:center;justify-content:center;
      font:900 18px Arial;cursor:pointer;box-shadow:0 8px 22px rgba(0,0,0,.35);position:relative;user-select:none;transition:transform .15s}
    .bubble:hover{transform:scale(1.06)}
    .cnt{position:absolute;top:-6px;right:-6px;min-width:20px;height:20px;border-radius:10px;background:#E5484D;color:#fff;font:700 11px Arial;display:flex;align-items:center;justify-content:center;padding:0 5px;border:2px solid #0F1220}
    .panel{width:340px;max-height:420px;display:none;flex-direction:column;background:#0F1220;color:#E8EBF7;border:1px solid #2A3150;border-radius:14px;
      box-shadow:0 14px 38px rgba(0,0,0,.45);font:13px ${FONT};overflow:hidden}
    .open .panel{display:flex}.open .bubble{display:none}
    .hd{display:flex;align-items:center;gap:8px;padding:10px 12px;border-bottom:1px solid #20263D;cursor:move;user-select:none}
    .hd b{font:700 13px ${FONT};flex:1}.hd .q{width:22px;height:22px;border-radius:7px;background:linear-gradient(135deg,#6C7BFF,#A35CFF);display:flex;align-items:center;justify-content:center;font:900 12px Arial;color:#fff}
    .ic{border:0;background:transparent;color:#8D94B3;cursor:pointer;font:14px Arial;padding:3px 6px;border-radius:6px}.ic:hover{background:#20263D;color:#fff}
    .list{overflow:auto;padding:8px}
    .it{display:flex;align-items:center;gap:8px;padding:8px;border-radius:10px;background:#171B2E;margin-bottom:6px}
    .it:hover{background:#1E2440}
    .k{width:30px;height:30px;border-radius:8px;display:flex;align-items:center;justify-content:center;font:700 10px Arial;color:#fff;flex:none}
    .k.video{background:#7C3AED}.k.audio{background:#DB2777}.k.hls,.k.dash{background:#0EA5E9}.k.page{background:#E11D48}
    .nm{flex:1;min-width:0}.nm div{white-space:nowrap;overflow:hidden;text-overflow:ellipsis;direction:ltr;text-align:left;font-size:12px}
    .nm small{color:#8D94B3;font-size:11px}
    .act{display:flex;gap:4px}
    .act button{border:0;border-radius:8px;width:30px;height:28px;cursor:pointer;font:700 14px Arial;color:#fff;background:#2A3150}
    .act button.dl{background:linear-gradient(90deg,#6C7BFF,#A35CFF)}.act button:hover{filter:brightness(1.15)}
    .empty{color:#8D94B3;font-size:12px;padding:10px 4px}
    .ft{display:flex;gap:6px;padding:8px;border-top:1px solid #20263D}
    .ft button{flex:1;border:0;border-radius:9px;background:#20263D;color:#E8EBF7;padding:7px;cursor:pointer;font:12px ${FONT}}
    .ft button:hover{background:#2A3150}
    .toast{position:absolute;bottom:56px;right:0;background:#16A34A;color:#fff;font:12px ${FONT};padding:6px 10px;border-radius:8px;display:none;white-space:nowrap}
  </style>
  <div class="wrap"><div class="bubble" title="QDM">Q<span class="cnt">0</span></div>
  <div class="panel"><div class="hd"><span class="q">Q</span><b class="ttl"></b><button class="ic min" title="">—</button><button class="ic cls" title="">✕</button></div>
  <div class="list"></div><div class="ft"><button class="all"></button><button class="allq"></button></div></div><div class="toast"></div></div>`;
  const wrap = pr.querySelector(".wrap"), bubble = pr.querySelector(".bubble"), cnt = pr.querySelector(".cnt"), listEl = pr.querySelector(".list");
  const toastEl = pr.querySelector(".toast");
  let mediaList = [], panelClosedHere = false;

  function fmtSize(n) { return n > 1073741824 ? (n / 1073741824).toFixed(2) + " GB" : n > 1048576 ? (n / 1048576).toFixed(1) + " MB" : n > 0 ? Math.round(n / 1024) + " KB" : ""; }
  function toast(ok) {
    toastEl.textContent = ok ? T("Sent to QDM ✓", "به QDM فرستاده شد ✓") : T("QDM is not running", "QDM اجرا نیست");
    toastEl.style.background = ok ? "#16A34A" : "#E5484D"; toastEl.style.display = "block";
    clearTimeout(toast.t); toast.t = setTimeout(() => toastEl.style.display = "none", 1800);
  }
  function entries() {
    const out = [];
    if (cfg.videoSite && location.pathname.length > 1) out.push({ kind: "page", name: document.title || location.hostname, page: true });
    return out.concat(mediaList.slice().reverse());
  }
  function render() {
    const items = entries();
    cnt.textContent = String(items.length);
    pr.querySelector(".ttl").textContent = T("Media on this page", "رسانه‌های این صفحه");
    pr.querySelector(".all").textContent = T("All links…", "همه‌ی لینک‌ها…");
    pr.querySelector(".allq").textContent = T("Media links to queue", "لینک‌های رسانه به صف");
    pr.querySelector(".min").title = T("Minimize", "کوچک کردن");
    pr.querySelector(".cls").title = T("Hide on this page", "بستن در این صفحه");
    listEl.textContent = "";
    if (!items.length) { const e = document.createElement("div"); e.className = "empty"; e.textContent = T("Play the video to detect it.", "ویدیو را پخش کنید تا شناسایی شود."); listEl.appendChild(e); }
    for (const m of items) {
      const d = document.createElement("div"); d.className = "it";
      const k = document.createElement("div"); k.className = "k " + m.kind;
      k.textContent = m.page ? "▶" : m.kind === "hls" ? "HLS" : m.kind === "dash" ? "DASH" : m.kind === "audio" ? "♪" : "▶";
      const nm = document.createElement("div"); nm.className = "nm";
      const a = document.createElement("div"); a.textContent = m.page ? m.name : (m.name || m.url);
      const sm = document.createElement("small");
      sm.textContent = m.page ? T("This video — choose quality", "همین ویدیو — انتخاب کیفیت")
        : [m.kind === "audio" ? T("Audio", "صدا") : m.kind === "video" ? T("Video", "ویدیو") : T("Stream", "استریم"), m.quality, fmtSize(m.size)].filter(Boolean).join(" • ");
      nm.append(a, sm);
      const act = document.createElement("div"); act.className = "act";
      const dl = document.createElement("button"); dl.className = "dl"; dl.textContent = "⬇"; dl.title = T("Download", "دانلود");
      const q = document.createElement("button"); q.textContent = "+"; q.title = T("Add to queue", "افزودن به صف");
      dl.onclick = async () => {
        const r = m.page ? await api.runtime.sendMessage({ type: "video", src: "" }).catch(() => null)
                         : await api.runtime.sendMessage({ type: "downloadMedia", item: m }).catch(() => null);
        toast(!!r?.ok);
      };
      q.onclick = async () => {
        const r = m.page ? await api.runtime.sendMessage({ type: "downloadUrl", url: location.href, queue: true, title: document.title }).catch(() => null)
                         : await api.runtime.sendMessage({ type: "downloadMedia", item: m, queue: true }).catch(() => null);
        toast(!!r?.ok);
      };
      act.append(dl, q);
      d.append(k, nm, act); listEl.appendChild(d);
    }
    const show = top && cfg.alive && cfg.floatingPanel && !cfg.panelOff && !panelClosedHere && items.length > 0;
    ph.style.display = show ? "block" : "none";
  }
  bubble.addEventListener("click", () => wrap.classList.add("open"));
  pr.querySelector(".min").addEventListener("click", () => wrap.classList.remove("open"));
  pr.querySelector(".cls").addEventListener("click", () => { panelClosedHere = true; render(); });
  pr.querySelector(".all").addEventListener("click", async () => { const r = await api.runtime.sendMessage({ type: "links", links: collectLinks(false) }).catch(() => null); toast(!!r?.ok); });
  pr.querySelector(".allq").addEventListener("click", async () => {
    const links = collectLinks(false, "media").concat(mediaList.filter(m => m.kind === "video" || m.kind === "audio").map(m => ({ url: m.url, text: m.name })));
    const r = await api.runtime.sendMessage({ type: "links", links, queue: true }).catch(() => null); toast(!!r?.ok);
  });
  // drag the panel by its header
  (() => {
    const hd = pr.querySelector(".hd"); let sx, sy, sr, sb, drag = false;
    hd.addEventListener("pointerdown", e => { if (e.target.closest("button")) return; drag = true; sx = e.clientX; sy = e.clientY; const r = ph.getBoundingClientRect(); sr = innerWidth - r.right; sb = innerHeight - r.bottom; hd.setPointerCapture(e.pointerId); });
    hd.addEventListener("pointermove", e => { if (!drag) return; ph.style.right = Math.max(4, sr - (e.clientX - sx)) + "px"; ph.style.bottom = Math.max(4, sb - (e.clientY - sy)) + "px"; });
    hd.addEventListener("pointerup", () => drag = false);
  })();

  // ======================================================== magnet links → QDM torrent window
  document.addEventListener("click", async (e) => {
    const a = e.target?.closest?.("a[href^='magnet:']");
    if (!a || !cfg.alive || !cfg.enabled || cfg.localOff || e.altKey) return;
    e.preventDefault(); e.stopPropagation();
    const r = await api.runtime.sendMessage({ type: "magnet", url: a.href }).catch(() => null);
    if (!r?.ok) location.href = a.href; // QDM unavailable: let the system handle it
  }, true);

  // ======================================================== link collector (context menu, panel, popup, Grabber)
  const MEDIA_EXT = /\.(mp4|mkv|webm|avi|mov|wmv|flv|m4v|3gp|ts|mp3|m4a|aac|flac|wav|ogg|opus|wma)(\?|#|$)/i;
  function collectLinks(selectionOnly, filter) {
    const sel = getSelection();
    const out = new Map();
    const add = (u, t) => {
      try {
        const a = new URL(u, location.href);
        if (!/^(https?|ftp):$/.test(a.protocol) && !(a.protocol === "magnet:")) return;
        if (filter === "media" && !MEDIA_EXT.test(a.pathname)) return;
        if (!out.has(a.href)) out.set(a.href, { url: a.href, text: (t || "").trim().slice(0, 200) });
      } catch {}
    };
    const nodes = [...document.querySelectorAll("a[href], img[src], video[src], source[src], audio[src]")];
    for (const n of nodes) {
      if (selectionOnly && sel && sel.rangeCount && !sel.containsNode(n, true)) continue;
      add(n.href || n.src, n.textContent || n.alt || n.title);
    }
    // selected plain-text URLs too
    if (selectionOnly && sel) for (const m of String(sel).matchAll(/(?:https?|ftp):\/\/[^\s"'<>]+|magnet:\?[^\s"'<>]+/gi)) add(m[0], "");
    return [...out.values()];
  }
  api.runtime.onMessage.addListener((msg, _s, send) => {
    if (msg.type === "collectLinks") { send(collectLinks(!!msg.selectionOnly, msg.filter)); return true; }
    if (msg.type === "mediaUpdate") { mediaList = msg.list || []; render(); }
    if (msg.type === "panelState") { cfg.panelOff = !!msg.off; render(); }
  });

  // ======================================================== start
  api.runtime.sendMessage({ type: "settings" }).then(s => {
    if (s) cfg = { ...cfg, ...s };
    if (cfg.videoButton) {
      (document.body || document.documentElement).appendChild(host);
      document.addEventListener("mousemove", onOver, { passive: true, capture: true });
      addEventListener("scroll", () => { if (current && host.style.display !== "none") place(current); }, { passive: true });
    }
    if (top) {
      (document.body || document.documentElement).appendChild(ph);
      api.runtime.sendMessage({ type: "media" }).then(l => { mediaList = l || []; render(); }).catch(() => render());
      let lastHref = location.href;  // single-page sites (YouTube, Instagram) change the address without reloading
      setInterval(() => { if (location.href !== lastHref) { lastHref = location.href; panelClosedHere = false; render(); } }, 1000);
    }
  }).catch(() => {});
})();
