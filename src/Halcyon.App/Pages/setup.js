// The parts Settings and the welcome page share: theme cards, search engine, default browser, and bringing data over.
'use strict';

const setup = (() => {
  const { call, esc } = halcyon;
  const plural = (n, one, many) => `${n.toLocaleString()} ${n === 1 ? one : many}`;

  /** Saves what's changed on the page (anything with data-key, and the theme cards) and draws it: render(settings). */
  function bind(render) {
    const set = async (key, value) => render(await call('settings.set', { key, value }));
    document.addEventListener('change', (e) => {
      const el = e.target;
      if (!el.dataset.key) return;
      set(el.dataset.key, el.type === 'checkbox' ? el.checked : el.type === 'number' ? Number(el.value) : el.value);
    });
    document.addEventListener('click', (e) => {
      const card = e.target.closest('[data-theme-name]');
      if (card) set('theme', card.dataset.themeName);
    });
    call('settings.get').then(render);
  }

  function drawThemes(box, s) {
    if (!box.children.length)
      box.innerHTML = s.themes.map((t) => `
        <button class="theme-card" data-theme-name="${t}">
          <div class="swatch sw-${t.toLowerCase()}"></div><b>${t}</b>
        </button>`).join('');
    // Only the mark moves, so a card picked with the keyboard keeps the focus.
    for (const card of box.children) card.setAttribute('aria-pressed', card.dataset.themeName === s.theme);
  }

  /** The search engine list, the suggestions switch, and what that switch sends. */
  function drawSearch(engine, suggest, info, s) {
    // Replace only the options: the <button><selectedcontent> inside the select must stay.
    engine.querySelectorAll('option').forEach((o) => o.remove());
    engine.insertAdjacentHTML('beforeend', s.searchEngines.map((e) =>
      `<option value="${esc(e)}"><span class="eorb">${esc(e[0])}</span>${esc(e)}</option>`).join(''));
    engine.value = s.searchEngine; // also refreshes <selectedcontent>
    suggest.checked = s.searchSuggestions;
    info.textContent = s.suggestionsAvailable
      ? 'While you type in the address bar or on the new tab page. What you type is sent to your search engine.'
      : `${s.searchEngine} doesn't offer suggestions; your history and bookmarks are still suggested.`;
  }

  /** "Default browser", kept up to date while you're over in Windows Settings. onState(state) can hide it. */
  function defaultBrowser(box, onState = () => {}) {
    box.innerHTML = `<label></label><button class="btn" hidden>Make default…</button><a class="btn" target="_blank" hidden>Get the installer</a>`;
    const [label, button, link] = box.children;
    let shown;
    const show = (d) => {
      onState(d);
      const state = !d.installed ? 'zip' : d.isDefault ? 'yes' : 'no';
      if (state === shown) return;
      shown = state;
      label.innerHTML = {
        zip: "Default browser<small>This copy wasn't installed, so Windows can't offer it. Install Halcyon to open links from other apps in it.</small>",
        yes: 'Halcyon is your default browser<small>Links in other apps open here.</small>',
        no: 'Default browser<small>Open links from other apps in Halcyon. This opens Windows Settings, where you choose Halcyon yourself.</small>',
      }[state];
      button.hidden = state !== 'no';
      link.hidden = state !== 'zip';
      link.href = d.releases;
    };
    const refresh = () => { if (!document.hidden) call('defaultBrowser.get').then(show, () => {}); };
    button.addEventListener('click', () => call('defaultBrowser.choose').then(show, () => {}));
    window.addEventListener('focus', refresh);
    setInterval(refresh, 3000);
    refresh();
  }

  /** Bringing bookmarks and history over from another browser. say(text, ok) reports; onBrowsers(count) can hide it all. */
  async function importer(box, say, onBrowsers = () => {}) {
    box.innerHTML = `
      <div class="importer" hidden>
        <select aria-label="Browser"><button><selectedcontent></selectedcontent></button></select>
        <span class="checks" style="margin:0">
          <label><input type="checkbox" checked> Bookmarks</label>
          <label><input type="checkbox" checked> History <small>(the last 20,000 pages)</small></label>
        </span>
        <button class="btn primary">Import</button>
      </div>
      <p hidden style="margin:6px 0 0;font-size:12.5px;color:var(--subtle)">No other browsers found on this PC.</p>`;
    const [row, none] = box.children, select = row.querySelector('select'), go = row.querySelector('.btn');
    const [bookmarks, history] = row.querySelectorAll('input');

    const browsers = await call('data.browsers');
    row.hidden = !browsers.length;
    none.hidden = browsers.length > 0;
    onBrowsers(browsers.length);
    if (!browsers.length) return;
    select.insertAdjacentHTML('beforeend', browsers.map((b) => `<option value="${b.index}">${esc(b.name)}</option>`).join(''));
    const chosen = () => browsers.find((b) => String(b.index) === select.value);
    const offer = (box, has) => { box.disabled = !has; box.checked = has; };
    const sync = () => { offer(bookmarks, chosen().bookmarks); offer(history, chosen().history); };
    select.addEventListener('change', sync);
    sync();

    go.addEventListener('click', async () => {
      const b = chosen(), wanted = { bookmarks: bookmarks.checked, history: history.checked };
      if (!wanted.bookmarks && !wanted.history) return say('Choose bookmarks, history or both.', false);
      go.disabled = true;
      say(`Bringing over from ${b.name}…`);
      try {
        const r = await call('data.importBrowser', { index: b.index, ...wanted });
        if (r.error) return say(r.error, false);
        const parts = [];
        if (wanted.bookmarks) parts.push(r.bookmarks ? `${plural(r.bookmarks, 'bookmark', 'bookmarks')} (in “Imported from ${b.name.replace(/ \(.*\)$/, '')}” on your bookmarks bar)` : 'no bookmarks');
        if (wanted.history) parts.push(r.history ? plural(r.history, 'page', 'pages') + ' of history' : 'no new history');
        say(`Brought over ${parts.join(' and ')}.`);
      } catch (err) { say(err.message, false); }
      finally { go.disabled = false; }
    });
  }

  /** A say(text, ok) that writes into a .status line. */
  const status = (line) => (text, ok = true) => { line.textContent = text; line.className = 'status ' + (ok ? 'ok' : 'error'); };

  return { bind, drawThemes, drawSearch, defaultBrowser, importer, status, plural };
})();
