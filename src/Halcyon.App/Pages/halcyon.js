// Halcyon internal-page runtime: RPC to the host, theming, small helpers.
// Transport is window.chrome.webview on Windows (WebView2). On Android the same message shape
// can go through addJavascriptInterface / WebMessagePort — only `transport` below needs to change.
'use strict';

const halcyon = (() => {
  const transport = window.chrome?.webview ?? null;
  const pending = new Map();
  const listeners = {};
  let seq = Math.floor(Math.random() * 2 ** 30); // so an answer meant for the page before this one matches nothing here

  transport?.addEventListener('message', (e) => {
    const m = e.data;
    if (m?.event) { (listeners[m.event] || []).forEach((f) => f(m.data)); return; }
    const p = pending.get(m?.id);
    if (!p) return;
    pending.delete(m.id);
    m.error ? p.reject(new Error(m.error)) : p.resolve(m.result);
  });

  function call(type, args = {}) {
    return new Promise((resolve, reject) => {
      if (!transport) return reject(new Error('Not running inside Halcyon'));
      const id = ++seq;
      pending.set(id, { resolve, reject });
      transport.postMessage({ id, type, args });
    });
  }

  function on(event, fn) { (listeners[event] ||= []).push(fn); }

  // Once the page has loaded and every call it made meanwhile has been answered and drawn, tell the host (it times
  // how long pages take to open when HALCYON_PERF_LOG is set). setTimeout lets answers that lead to more calls make them first.
  window.addEventListener('load', () => {
    const check = () => {
      if (pending.size > 0) return setTimeout(check, 5);
      requestAnimationFrame(() => requestAnimationFrame(() => call('perf').catch(() => {})));
    };
    setTimeout(check, 0);
  }, { once: true });

  function applyTheme(t) {
    if (!t) return;
    const name = String(t.name || 'sky').toLowerCase();
    document.documentElement.dataset.theme = name;
    // Private windows: dark violet look (aero.css [data-private]) and a note on the new tab page.
    document.documentElement.toggleAttribute('data-private', !!t.private);
    document.documentElement.toggleAttribute('data-sounds', t.sounds !== false);
    if (!t.private) try { localStorage.setItem('halcyon.theme', name); } catch {}
  }

  // The host writes the theme into <html> as it serves the page. Without it (an old copy), use the last theme seen,
  // then confirm with the host.
  if (!document.documentElement.dataset.theme)
    try { document.documentElement.dataset.theme = localStorage.getItem('halcyon.theme') || 'sky'; } catch {}
  on('theme', applyTheme);
  call('theme').then(applyTheme).catch(() => {});

  const esc = (s) => String(s ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));

  function host(url) {
    try { return new URL(url).hostname.replace(/^www\./, ''); } catch { return url; }
  }

  /** The part of an address people know a site by: "wikipedia.org" for en.m.wikipedia.org, but all of bt.co.uk. */
  function siteName(url) {
    const parts = host(url).split('.');
    const prefix = /^(www\d?|m|mobile|amp|[a-z]{2}|[a-z]{2}-[a-z]{2,4})$/, suffix = /^(com?|org|net|gov|edu|ac|or|ne|go|gob)$/;
    while (parts.length > 2 && prefix.test(parts[0]) && !(parts.length === 3 && suffix.test(parts[1]))) parts.shift();
    return parts.join('.');
  }

  function initial(title, url) {
    const s = (siteName(url) || title || '?').trim();
    return (s[0] || '?').toUpperCase();
  }

  /** Deterministic hue per site so letter orbs differ but stay on-palette. */
  function hue(url) {
    let h = 0;
    for (const c of host(url)) h = (h * 31 + c.charCodeAt(0)) >>> 0;
    return [195, 205, 170, 150, 215, 185][h % 6];
  }

  // Pause decorative animations while the tab is hidden (see .halcyon-hidden in aero.css).
  // CSS animation-play-state only applies at the next style recalc, and hidden pages don't render, so it would
  // 'pause' too late. Web Animations pause()/play() freeze and resume at the exact current time.
  const syncHidden = () => {
    document.documentElement.classList.toggle('halcyon-hidden', document.hidden);
    for (const a of document.getAnimations()) document.hidden ? a.pause() : a.play();
  };
  document.addEventListener('visibilitychange', syncHidden);
  syncHidden();

  // The pop's sound: a quick upward glide, lower for big bubbles, never quite the same twice. It's the page's copy of
  // SoundSynth.Pop (Halcyon.Core), played here through Web Audio so it lands exactly with the burst. The context is made on
  // the first pop: that's a click, so the autoplay rules let it start.
  let audio;
  function popSound(width) {
    if (!document.documentElement.hasAttribute('data-sounds')) return;
    try {
      audio ||= new AudioContext();
      if (audio.state === 'suspended') audio.resume();
      const size = Math.min(1, Math.max(0, (width - 14) / 46));      // bubbles are 14–60px
      const detune = 1 + (Math.random() - 0.5) * 0.12;
      const from = (900 - 350 * size) * detune, to = (1500 - 500 * size) * detune;
      const t = audio.currentTime;
      const osc = new OscillatorNode(audio, { type: 'sine', frequency: from });
      osc.frequency.setTargetAtTime(to, t, 0.012);
      const gain = new GainNode(audio, { gain: 0 });
      gain.gain.setValueAtTime(0, t);
      gain.gain.linearRampToValueAtTime(0.13, t + 0.003);             // the same peak as the host's sounds
      gain.gain.setTargetAtTime(0, t + 0.003, 0.02);
      osc.connect(gain).connect(audio.destination);
      osc.start(t);
      osc.stop(t + 0.12);
      window.__halcyonPops = (window.__halcyonPops || 0) + 1;           // lets tests see a pop was voiced
    } catch {}
  }

  /** Rising decorative bubbles. With interactive=true they glow on hover and pop when clicked. */
  function bubbles(count = 14, { interactive = false } = {}) {
    const box = document.createElement('div');
    box.className = 'bubbles' + (interactive ? ' interactive' : '');
    box.setAttribute('aria-hidden', 'true');

    // initial=true scatters bubbles mid-flight; a respawn starts from below the bottom edge.
    const launch = (b, initial) => {
      const size = 14 + Math.random() * 46;
      b.style.width = b.style.height = size + 'px';
      b.style.left = Math.random() * 100 + 'vw';
      b.style.animationDuration = 14 + Math.random() * 18 + 's';
      b.style.animationDelay = initial ? -Math.random() * 30 + 's' : '0s';
    };

    function pop(e) {
      const b = e.currentTarget;
      if (b.dataset.popping) return;
      b.dataset.popping = '1';
      const r = b.getBoundingClientRect();
      const cx = r.left + r.width / 2, cy = r.top + r.height / 2;
      popSound(r.width);

      // Freeze the bubble exactly where it is, then let it swell and vanish. The position goes into `translate`
      // (not `transform`): the swell animates `scale`, which CSS applies after `transform` but not after `translate`,
      // so a frozen transform would have its offset scaled and the bubble would jump.
      const m = new DOMMatrix(getComputedStyle(b).transform);
      b.style.animation = 'none';
      b.style.translate = `${m.m41}px ${m.m42}px`;
      const fade = b.animate(
        [{ scale: 1, opacity: getComputedStyle(b).opacity }, { scale: 1.45, opacity: 0 }],
        { duration: 170, easing: 'ease-out', fill: 'forwards' });

      // A bright ring flashes outward…
      const ring = document.createElement('span');
      ring.className = 'pop-ring';
      Object.assign(ring.style, { left: cx - r.width / 2 + 'px', top: cy - r.height / 2 + 'px', width: r.width + 'px', height: r.height + 'px' });
      box.appendChild(ring);
      ring.animate([{ scale: 0.9, opacity: 0.95 }, { scale: 1.9, opacity: 0 }], { duration: 320, easing: 'cubic-bezier(.2,.7,.3,1)' })
        .finished.then(() => ring.remove(), () => ring.remove());

      // …and droplets spray off in every direction.
      const drops = 7 + Math.round(r.width / 12);
      for (let i = 0; i < drops; i++) {
        const d = document.createElement('b');
        d.className = 'pop-drop';
        const s = 4 + Math.random() * Math.max(4, r.width / 7);
        Object.assign(d.style, { left: cx - s / 2 + 'px', top: cy - s / 2 + 'px', width: s + 'px', height: s + 'px' });
        box.appendChild(d);
        const angle = (i / drops) * Math.PI * 2 + Math.random() * 0.6;
        const dist = r.width * 0.8 + 18 + Math.random() * 36;
        const dx = Math.cos(angle) * dist, dy = Math.sin(angle) * dist;
        d.animate(
          [{ translate: '0 0', scale: 1, opacity: 1 },
           { translate: `${dx}px ${dy + 8}px`, scale: 0.3, opacity: 0 }], // a hint of gravity
          { duration: 420 + Math.random() * 260, easing: 'cubic-bezier(.15,.75,.35,1)' })
          .finished.then(() => d.remove(), () => d.remove());
      }

      // Then a fresh bubble rises from the bottom, so the page never runs dry.
      fade.finished.then(() => {
        fade.cancel();
        b.style.translate = '';
        b.style.animation = '';
        launch(b, false);
        delete b.dataset.popping;
      }, () => {});
    }

    for (let i = 0; i < count; i++) {
      const b = document.createElement('i');
      launch(b, true);
      if (interactive) b.addEventListener('pointerdown', pop);
      box.appendChild(b);
    }
    document.body.prepend(box);
  }

  const icons = {
    trash: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M4 7h16M9 7V4h6v3M6 7l1 13h10l1-13"/></svg>',
    edit: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M4 20h4L19 9l-4-4L4 16z"/></svg>',
    folder: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linejoin="round"><path d="M3 6h6l2 2h10v11H3z"/></svg>',
    open: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M14 4h6v6M20 4l-9 9M18 14v6H4V6h6"/></svg>',
    x: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round"><path d="M7 7l10 10M17 7L7 17"/></svg>',
    search: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round"><circle cx="10.5" cy="10.5" r="6.5"/><path d="M15.2 15.2L20 20"/></svg>',
    clock: '<svg viewBox="0 0 24 24" fill="none" stroke="white" stroke-width="2.2" stroke-linecap="round"><circle cx="12" cy="12" r="8.5"/><path d="M12 7v5l3.5 2"/></svg>',
    star: '<svg viewBox="0 0 24 24" fill="white"><path d="M12 2.5l2.9 6.1 6.6.7-5 4.5 1.4 6.6L12 17l-5.9 3.4 1.4-6.6-5-4.5 6.6-.7z"/></svg>',
    down: '<svg viewBox="0 0 24 24" fill="none" stroke="white" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round"><path d="M12 4v11M7 10.5l5 5 5-5M5 20h14"/></svg>',
    gear: '<svg viewBox="0 0 24 24" fill="none" stroke="white" stroke-width="2.2" stroke-linecap="round"><circle cx="12" cy="12" r="3.5"/><path d="M12 2.5V5M12 19v2.5M2.5 12H5M19 12h2.5M5.3 5.3l1.8 1.8M16.9 16.9l1.8 1.8M5.3 18.7l1.8-1.8M16.9 7.1l1.8-1.8"/></svg>',
  };

  function debounce(fn, ms = 200) {
    let t;
    return (...a) => { clearTimeout(t); t = setTimeout(() => fn(...a), ms); };
  }

  function dayLabel(ms) {
    const d = new Date(ms), today = new Date();
    const strip = (x) => new Date(x.getFullYear(), x.getMonth(), x.getDate()).getTime();
    const diff = Math.round((strip(today) - strip(d)) / 86400000);
    if (diff === 0) return 'Today';
    if (diff === 1) return 'Yesterday';
    return d.toLocaleDateString(undefined, { weekday: 'long', month: 'long', day: 'numeric', year: d.getFullYear() === today.getFullYear() ? undefined : 'numeric' });
  }

  /**
   * Redraws a list of [data-id] rows and puts the keyboard back where it was: on the same button of the same row, or, if
   * that row is gone, on the one that took its place. Otherwise the next Tab would start at the top of the page.
   */
  function redraw(box, html) {
    const was = box.contains(document.activeElement) ? document.activeElement : null;
    const rowsNow = () => [...box.querySelectorAll('[data-id]')];
    const old = was?.closest('[data-id]'), at = old ? rowsNow().indexOf(old) : -1;
    box.innerHTML = html;
    if (at < 0) return;
    const rows = rowsNow();
    const row = rows.find((r) => r.dataset.id === old.dataset.id) ?? rows[Math.min(at, rows.length - 1)];
    const act = was.dataset.act;
    ((act && row?.querySelector(`[data-act="${act}"]`)) || row?.querySelector('a, button'))?.focus();
  }

  const time = (ms) => new Date(ms).toLocaleTimeString(undefined, { hour: 'numeric', minute: '2-digit' });

  return { call, on, esc, host, initial, hue, bubbles, icons, debounce, dayLabel, redraw, time };
})();
