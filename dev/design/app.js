"use strict";

const $ = (selector) => document.querySelector(selector);
const desktop = $("#desktop");
const main = $("#main");
const dock = $("#dock");
const dialog = $("#dialog");
const icons = {
  home: "E80F", history: "E81C", book: "E82D", snippets: "E8C8", settings: "E713", mic: "E720",
  more: "E712", minimize: "E921", maximize: "E922", restore: "E923", close: "E8BB", arrow: "E72A",
  back: "E72B", words: "E8FD", speed: "E81C", document: "E8A5", chat: "E8BD", mail: "E715",
  code: "E943", copy: "E8C8", search: "E721", add: "E710", edit: "E70F", delete: "E74D",
  stop: "E71A", play: "E768", pause: "E769", check: "E73E", warning: "E7BA", download: "E896",
};

function icon(name) {
  return `<span class="icon" aria-hidden="true">&#x${icons[name]};</span>`;
}

function safe(value) {
  const entities = { "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" };
  return String(value ?? "").replace(/[&<>"']/g, (character) => entities[character]);
}

function read(key, fallback) {
  try {
    return JSON.parse(localStorage.getItem(`whisper-design-v1-${key}`)) ?? fallback;
  } catch {
    return fallback;
  }
}

function save(key, value) {
  try {
    localStorage.setItem(`whisper-design-v1-${key}`, JSON.stringify(value));
  } catch {
    // Preview interactions remain available if the browser disables local storage.
  }
}

const number = new Intl.NumberFormat();
const shortTime = new Intl.DateTimeFormat(undefined, { hour: "numeric", minute: "2-digit" });
const longDate = new Intl.DateTimeFormat(undefined, { weekday: "long", month: "long", day: "numeric" });
const shortDate = new Intl.DateTimeFormat(undefined, { month: "short", day: "numeric" });

function dateAt(daysAgo, hour, minute) {
  const date = new Date();
  date.setDate(date.getDate() - daysAgo);
  date.setHours(hour, minute, 0, 0);
  return date.toISOString();
}

const examples = [
  { id: "sample-1", time: dateAt(0, 10, 42), app: "Visual Studio Code", kind: "code", duration: 14, text: "Create a test that covers restarting the capture session after the microphone changes. Make sure the current dictation is saved before opening the new device." },
  { id: "sample-2", time: dateAt(0, 9, 18), app: "Outlook", kind: "mail", duration: 16, text: "Hi Maya, I’ve added the updated mockups to the shared folder. Could you take a look at the compact layout before our review tomorrow? Thanks!" },
  { id: "sample-3", time: dateAt(1, 16, 5), app: "Microsoft Teams", kind: "chat", duration: 9, text: "I can cover the first ten minutes of the demo. Let’s start with the recording bar, then show how to find an earlier transcript." },
  { id: "sample-4", time: dateAt(1, 13, 27), app: "Notepad", kind: "document", duration: 12, text: "Try the keyboard shortcut in a small window and on a second monitor. Check that the bar stays visible above the taskbar." },
  { id: "sample-5", time: dateAt(2, 11, 16), app: "Visual Studio Code", kind: "code", duration: 11, text: "Check that the history search matches text from the transcript and the name of the destination app." },
  { id: "sample-6", time: dateAt(8, 14, 50), app: "Outlook", kind: "mail", duration: 17, text: "Here are the two options for Friday. We can do a brief call in the morning or review the files together in the afternoon." },
];

const settings = Object.assign({
  theme: "light", microphone: "Default microphone", shortcut: "Alt + W", dockVisible: true,
  dockPosition: "center", startAtLogin: false, sounds: false, saveHistory: true, keepAudio: false, retention: "forever",
}, read("settings", {}));

const state = {
  page: "overview", settingsTab: "general", mode: "windowed", minimized: false,
  records: read("history", examples), selected: null, query: "", filter: "all", lastResult: null,
  dictionary: read("dictionary", [
    { id: "word-1", name: "PostgreSQL", detail: "Preferred spelling" },
    { id: "word-2", name: "Wi-Fi", detail: "Preferred spelling" },
    { id: "word-3", name: "Shishir", detail: "Name" },
  ]),
  snippets: read("snippets", [
    { id: "snippet-1", name: "weekly update", detail: "Here’s my weekly update:\n\nCompleted\n• \n\nNext up\n• " },
    { id: "snippet-2", name: "thanks note", detail: "Thanks for taking the time to review this. Let me know what you think." },
  ]),
  capture: "idle", scenario: "speech", menu: false, resultIndex: 0, captureTimer: 0, toastTimer: 0,
  setupStep: 0, setupTested: false, shortcutKey: null, playback: null, demoDraft: "", demoTarget: null, lastInserted: false,
};

const pages = [
  ["overview", "Overview", "home"], ["history", "History", "history"],
  ["dictionary", "Dictionary", "book"], ["snippets", "Snippets", "snippets"],
];
const settingsTabs = [["general", "General"], ["appearance", "Appearance"], ["privacy", "Privacy"], ["model", "Engine"]];
const waveLevels = [8, 15, 11, 23, 34, 16, 47, 61, 28, 50, 76, 42, 29, 59, 83, 66, 46, 71, 54, 28, 44, 31, 47, 28, 16, 24, 16, 10];
const demoLines = [
  "Let’s review the Windows layout at a smaller size, then try the floating bar while a different app has focus.",
  "Send Maya the updated design and ask if the new history view makes it easier to find earlier recordings.",
  "Update the project notes. The next milestone is to finish the design review and confirm the recording workflow.",
];

function wave(mini = false, active = false) {
  const levels = mini ? [3, 6, 10, 13, 17, 19, 20, 19, 17, 13, 10, 6, 3] : waveLevels;
  return `<div class="${mini ? "dock-wave" : "waveform"}${active ? " active" : ""}" aria-hidden="true">${levels.map((level, index) =>
    `<i style="--level:${mini ? level : level + "%"}${mini ? "px" : ""};--delay:${-(mini ? Math.abs(index - 6) : index) * .047}s;--alpha:${.42 + level / 160}"></i>`).join("")}</div>`;
}

function iconButton(action, label, glyph, options = "") {
  return `<button type="button" class="icon-button" data-action="${action}" aria-label="${label}" title="${label}" ${options}>${icon(glyph)}</button>`;
}

function button(action, label, glyph = "", style = "", options = "") {
  return `<button type="button" class="button ${style}" data-action="${action}" ${options}>${glyph ? icon(glyph) : ""}${label}</button>`;
}

function keycaps(shortcut) {
  return `<span class="keycaps" aria-label="${safe(shortcut)}">${shortcut.split(" + ").map((key) => `<kbd>${safe(key)}</kbd>`).join("")}</span>`;
}

function navLink(page, label, glyph) {
  return `<button type="button" class="nav-button" data-page="${page}" aria-label="${label}" title="${label}"${state.page === page ? ' aria-current="page"' : ""}>${icon(glyph)}<span>${label}</span></button>`;
}

function updateShell() {
  document.body.dataset.theme = settings.theme;
  document.documentElement.style.colorScheme = settings.theme;
  desktop.dataset.mode = state.mode;
  desktop.dataset.minimized = state.minimized;
  dock.dataset.position = settings.dockPosition;
  dock.style.justifySelf = { left: "start", center: "center", right: "end" }[settings.dockPosition] || "center";
  document.querySelectorAll("[data-mode]").forEach((item) => {
    if (item.tagName === "BUTTON") item.setAttribute("aria-pressed", String(item.dataset.mode === state.mode));
  });
  $("#window-controls").innerHTML = [
    ["minimize", "Minimize window", "minimize"],
    ["maximize", ["windowed", "compact"].includes(state.mode) ? "Maximize window" : "Restore window size", ["windowed", "compact"].includes(state.mode) ? "maximize" : "restore"],
    ["minimize", "Close to tray", "close"],
  ].map(([action, label, glyph]) => iconButton(action, label, glyph)).join("");
}

function renderNav() {
  $("#navigation").innerHTML = pages.map((item) => navLink(...item)).join("");
  $("#sidebar-footer").innerHTML = `${navLink("settings", "Settings", "settings")}
    <button type="button" class="engine-status" data-action="engine" aria-label="View local engine settings" title="View local engine settings">
      <span class="status-dot" aria-hidden="true"></span><span><strong>Local engine ready</strong><small>Whisper Small.en · CUDA</small></span>
    </button>`;
}

function formatDuration(seconds) {
  return `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, "0")}`;
}

function relativeDate(value) {
  const date = new Date(value);
  const yesterday = new Date();
  yesterday.setDate(yesterday.getDate() - 1);
  if (date.toDateString() === new Date().toDateString()) return "Today";
  if (date.toDateString() === yesterday.toDateString()) return "Yesterday";
  return shortDate.format(date);
}

function transcriptRow(record, overview = false) {
  return `<div class="transcript-row">
    <button type="button" class="transcript-open" data-action="open-transcript" data-id="${safe(record.id)}" ${overview ? "" : `aria-pressed="${record.id === state.selected}"`}>
      <span class="transcript-icon" data-kind="${safe(record.kind)}">${icon(record.kind)}</span>
      <span style="min-width:0"><span class="transcript-title">${safe(record.text)}</span>
      <span class="transcript-meta">${safe(record.app)} · ${formatDuration(record.duration)}</span></span>
    </button>
    <div class="row-end"><span class="row-time">${overview ? `${relativeDate(record.time)}, ` : ""}${shortTime.format(new Date(record.time))}</span>
    ${iconButton("copy-transcript", "Copy transcript", "copy", `data-id="${safe(record.id)}"`)}</div>
  </div>`;
}

function pageHeader(title, sub = "", action = "") {
  return `<header class="page-header"><div><h1>${title}</h1>${sub ? `<p>${sub}</p>` : ""}</div>${action}</header>`;
}

function renderOverview() {
  const words = state.records.reduce((sum, record) => sum + record.text.trim().split(/\s+/).length, 0);
  const duration = state.records.reduce((sum, record) => sum + record.duration, 0);
  const stats = [["Dictations", state.records.length, "mic"], ["Words dictated", words, "words"],
    ["Speaking pace", duration ? `${number.format(Math.round(words * 60 / duration))} wpm` : "—", "speed"]];
  return `<div class="page">
    ${pageHeader("Overview", longDate.format(new Date()), button("setup", "Quick setup", "settings"))}
    <section class="hero" aria-labelledby="hero-title">
      <div><h2 id="hero-title">Dictate in any app</h2><p>Hold the shortcut to talk and release to insert. Double-tap the last key for hands-free dictation.</p>
        <div class="hero-actions">${captureButton()}${keycaps(settings.shortcut)}</div></div>
      <div class="hero-wave${state.capture === "listening" ? " active" : ""}">${wave()}</div>
    </section>
    <section class="stats" aria-label="Dictation statistics">${stats.map(([label, value, glyph]) =>
      `<div class="stat"><span class="tile-icon">${icon(glyph)}</span><span><small>${label}</small><strong>${typeof value === "number" ? number.format(value) : value}</strong></span></div>`).join("")}</section>
    <section aria-labelledby="recent-title"><div class="section-title"><h2 id="recent-title">Recent dictations</h2>
      <button type="button" class="text-button" data-page="history">View history ${icon("arrow")}</button></div>
      <div class="transcript-list">${state.records.length ? state.records.slice(0, 3).map((record) => transcriptRow(record, true)).join("") : '<div class="empty"><strong>No dictations yet</strong>Run a demo dictation to see it here.</div>'}</div>
    </section></div>`;
}

function renderHistory() {
  return `<div class="page">
    ${pageHeader("History", "Browse your saved dictations.", button("export", "Export text", "download", "", state.records.length ? "" : "disabled"))}
    <div class="history-tools"><label class="search">${icon("search")}<span class="visually-hidden">Search dictations</span>
    <input type="search" id="history-search" value="${safe(state.query)}" placeholder="Search dictations…"></label>
    <select id="history-filter" aria-label="Date range">${[["all", "All dates"], ["today", "Today"], ["week", "Last 7 days"]]
      .map(([value, label]) => `<option value="${value}"${value === state.filter ? " selected" : ""}>${label}</option>`).join("")}</select></div>
    <div id="history-results">${historyResults()}</div>
  </div>`;
}

function historyResults() {
  const query = state.query.trim().toLocaleLowerCase();
  const cutoff = new Date();
  cutoff.setHours(0, 0, 0, 0);
  if (state.filter === "week") cutoff.setDate(cutoff.getDate() - 6);
  const results = state.records.filter((record) =>
    (state.filter === "all" || new Date(record.time) >= cutoff) && `${record.text} ${record.app}`.toLocaleLowerCase().includes(query));
  const grouped = Map.groupBy(results, (record) => relativeDate(record.time));
  const selected = results.find((record) => record.id === state.selected);
  return `<div class="history-layout${selected ? " has-detail" : ""}"><div class="history-list">
    ${results.length ? Array.from(grouped, ([group, records]) => `<section class="history-group"><h2>${safe(group)}</h2><div class="transcript-list">${records.map((record) => transcriptRow(record)).join("")}</div></section>`).join("")
    : `<div class="transcript-list empty"><strong>${state.records.length ? "No results" : "No dictations yet"}</strong>${state.records.length ? "Try another search or date range." : "Your demo dictations will appear here."}</div>`}
    </div>${selected ? transcriptDetail(selected) : '<section class="detail empty"><strong>Select a dictation</strong>Read, copy, or delete its transcript.</section>'}</div>`;
}

function transcriptDetail(record) {
  const id = `data-id="${safe(record.id)}"`;
  const playback = state.playback?.id === record.id ? state.playback : null;
  return `<section class="detail" aria-label="Transcript details">
    <button type="button" class="text-button detail-back" data-action="back-to-history">${icon("back")} Back to list</button>
    <div class="detail-heading"><div><h2>${safe(record.app)}</h2><span class="transcript-meta">${longDate.format(new Date(record.time))} · ${shortTime.format(new Date(record.time))} · ${formatDuration(record.duration)}</span></div>
      ${iconButton("delete-transcript", "Delete transcript", "delete", id)}</div>
    <p class="transcript-body">${safe(record.text)}</p><div class="detail-actions">
      ${button("copy-transcript", "Copy text", "copy", "primary", id)}${(record.audio ?? record.id.startsWith("sample-")) ? button("play", playback ? "Stop preview" : "Preview playback", playback ? "pause" : "play", "", id) : ""}</div>
    ${playback ? `<div class="playback"><progress id="playback-progress" max="100" value="0" aria-label="Demo playback progress"></progress><span>Simulated</span></div>` : ""}</section>`;
}

function renderLibrary(page) {
  const dictionary = page === "dictionary";
  const noun = dictionary ? "word" : "snippet";
  return `<div class="page">${pageHeader(dictionary ? "Dictionary" : "Snippets",
    dictionary ? "Save names and terms you dictate often." : "Expand a spoken phrase into reusable text.", button("edit-entry", `Add ${noun}`, "add", "primary"))}
    <section class="library-list" aria-label="Saved ${noun}s">
      ${state[page].length ? state[page].map((entry) => `<div class="library-row"><div><strong>${safe(entry.name)}</strong><p>${safe(entry.detail).replaceAll("\n", " ")}</p></div>
      <span class="detail-actions">${iconButton("edit-entry", `Edit ${noun}`, "edit", `data-id="${safe(entry.id)}"`)}${iconButton("delete-entry", `Delete ${noun}`, "delete", `data-id="${safe(entry.id)}"`)}</span></div>`).join("")
        : `<div class="empty"><strong>No ${noun}s yet</strong>Add a ${noun} when you need it.</div>`}
    </section></div>`;
}

function settingRow(title, description, control) {
  return `<div class="setting-row"><div><strong>${title}</strong><p>${description}</p></div>${control}</div>`;
}

function settingGroup(title, rows) {
  return `<section class="settings-section"><h2>${title}</h2><div class="setting-group">${rows.join("")}</div></section>`;
}

function toggle(key, label) {
  return `<button type="button" class="toggle" data-action="toggle" data-key="${key}" role="switch" aria-label="${label}" aria-checked="${settings[key]}"></button>`;
}

function selectSetting(key, label, choices) {
  return `<select data-setting="${key}" aria-label="${label}">${choices.map(([value, text]) =>
    `<option value="${safe(value)}"${settings[key] === value ? " selected" : ""}>${safe(text)}</option>`).join("")}</select>`;
}

function renderSettings() {
  const content = {
    general: () => settingGroup("Dictation", [
      settingRow("Push-to-talk shortcut", "Hold to record and release to finish.", button("shortcut", safe(settings.shortcut), "edit")),
      settingRow("Microphone", "Choose the input for dictation.", selectSetting("microphone", "Microphone", [["Default microphone", "System default"], ["Microphone Array", "Microphone Array"], ["USB microphone", "USB microphone"]])),
      settingRow("Microphone check", "Preview the first-run microphone test.", button("microphone-test", "Test input", "mic")),
      settingRow("Recording sounds", "Play a cue when recording starts or stops.", toggle("sounds", "Recording sounds")),
    ]) + settingGroup("Windows", [settingRow("Start with Windows", "Keep the shortcut available after you sign in.", toggle("startAtLogin", "Start with Windows"))]),
    appearance: () => settingGroup("Appearance", [
      settingRow("App theme", "Choose the appearance of the main window.", selectSetting("theme", "App theme", [["light", "Light"], ["dark", "Dark"]])),
      settingRow("Show bar when idle", "The bar always appears during recording and processing.", toggle("dockVisible", "Show bar when idle")),
      settingRow("Bar alignment", "Choose where the bar sits along the bottom edge.", selectSetting("dockPosition", "Bar alignment", [["left", "Left"], ["center", "Center"], ["right", "Right"]])),
    ]),
    privacy: () => settingGroup("Local storage", [
      settingRow("Save dictation history", "Keep new transcripts available on this PC.", toggle("saveHistory", "Save dictation history")),
      settingRow("Keep recordings", "Keep new audio in history for playback.", toggle("keepAudio", "Keep recordings")),
      settingRow("Transcript retention", "Choose how long to keep older transcripts.", selectSetting("retention", "Transcript retention", [["forever", "Until deleted"], ["90", "90 days"], ["30", "30 days"]])),
      settingRow("Clear history", "Remove every transcript from this preview.", button("clear-history", "Clear history", "delete", "danger", state.records.length ? "" : "disabled")),
    ]),
    model: () => settingGroup("Speech recognition", [
      settingRow("Model", "Quantized Whisper Small.en · English dictation", '<span class="engine-value">Installed</span>'),
      settingRow("Inference device", "NVIDIA GeForce RTX 3060 Laptop GPU · 6 GB", '<span class="engine-value">CUDA</span>'),
      settingRow("CPU fallback", "Available if the GPU engine cannot start.", '<span class="engine-value">Available</span>'),
      settingRow("Connection", "Audio is processed on the device.", '<span class="engine-value">Offline</span>'),
    ]),
  };
  return `<div class="page">${pageHeader("Settings")}
    <div class="tabs" role="tablist" aria-label="Settings sections">${settingsTabs.map(([id, label]) =>
      `<button type="button" id="tab-${id}" role="tab" aria-controls="settings-content" aria-selected="${id === state.settingsTab}" data-action="settings-tab" data-id="${id}" tabindex="${id === state.settingsTab ? 0 : -1}">${label}</button>`).join("")}</div>
    <div id="settings-content" role="tabpanel" aria-labelledby="tab-${state.settingsTab}">${content[state.settingsTab]()}</div></div>`;
}

function renderPage() {
  const renderers = { overview: renderOverview, history: renderHistory, dictionary: () => renderLibrary("dictionary"), snippets: () => renderLibrary("snippets"), settings: renderSettings, demo: renderDemoEditor };
  main.innerHTML = renderers[state.page]();
  renderNav();
}

function renderDemoEditor() {
  return `<div class="page">${pageHeader("Text insertion preview", "Place the cursor in the sample editor, then start and finish a demo dictation from the bar.", button("end-demo", "Back to PhraseNow", "back"))}
    <label class="form-field">Sample editor<textarea class="demo-editor" id="demo-editor" placeholder="Your demo transcript appears here…">${safe(state.demoDraft)}</textarea></label></div>`;
}

function go(page, keepSelection = false) {
  stopPlayback();
  state.page = page;
  if (page === "history" && !keepSelection) state.selected = null;
  state.minimized = false;
  renderPage();
  main.scrollTop = 0;
  updateShell();
  renderDock();
  main.focus({ preventScroll: true });
}

function rerenderHistory() {
  const results = $("#history-results");
  if (results) results.innerHTML = historyResults();
}

function renderDock() {
  const live = state.capture === "listening";
  const busy = state.capture === "processing";
  const idle = ["idle", "done"].includes(state.capture);
  const hidden = !settings.dockVisible && idle && !state.minimized;
  const notice = state.capture === "error" ? "Check microphone" : "No speech · Retry";
  const entering = live && !dock.querySelector("div.dock-bar");
  const grip = entering ? dock.querySelector(".dock-grip")?.getBoundingClientRect() : null;
  const motion = entering ? ` style="--from-width:${grip?.width || 48}px;--from-height:${grip?.height || 5.5}px"` : "";
  const content = idle ? `<button type="button" class="dock-main" data-action="capture" aria-label="Dictate · ${safe(settings.shortcut)}. Right-click for options" aria-haspopup="true" aria-expanded="${state.menu}" aria-controls="dock-menu">
      <span class="dock-tip">Dictate <b>${safe(settings.shortcut)}</b></span>
      <span class="dock-grip">${icon("mic")}</span></button>`
    : live || busy ? `<div class="dock-bar${entering ? " entering" : ""}"${motion}>
      ${iconButton("cancel-capture", "Cancel dictation", "close")}
      ${live ? wave(true, true) + iconButton("capture", "Finish dictation", "check") : "<span>Transcribing…</span>"}</div>`
    : `<button class="dock-bar" data-action="${state.capture === "error" ? "microphone-test" : "capture"}">${notice}</button>`;
  dock.innerHTML = hidden ? "" : `${content}
    <div class="dock-menu" id="dock-menu" ${state.menu ? "" : "hidden"}>
      ${state.minimized ? '<button type="button" data-action="restore">Show PhraseNow</button>' : ""}
      <button type="button" data-page="history">Open history</button>
      <button type="button" data-action="demo-editor">Try text insertion</button>
      <button type="button" data-action="copy-last" ${state.lastResult ? "" : "disabled"}>Copy last transcript</button>
      <button type="button" data-action="demo-silence">Preview no speech</button>
      <button type="button" data-action="demo-mic-error">Preview microphone error</button>
      <button type="button" data-action="bar-settings">Bar settings</button>
    </div>`;
  $(".hero-wave")?.classList.toggle("active", state.capture === "listening");
  const overviewButton = $("#overview-capture");
  if (overviewButton) {
    const next = state.capture === "listening" ? "Stop dictation" : state.capture === "processing" ? "Transcribing…" : "Start dictation";
    overviewButton.disabled = state.capture === "processing";
    overviewButton.firstElementChild.innerHTML = state.capture === "listening" ? "&#xE71A;" : "&#xE720;";
    overviewButton.lastElementChild.textContent = next;
  }
}

function captureButton() {
  const label = state.capture === "listening" ? "Stop dictation" : state.capture === "processing" ? "Transcribing…" : "Start dictation";
  return button("capture", `<span>${label}</span>`, state.capture === "listening" ? "stop" : "mic", "primary", `id="overview-capture"${state.capture === "processing" ? " disabled" : ""}`);
}

function announce(message, visual = false) {
  $("#announce").textContent = message;
  if (!visual) return;
  clearTimeout(state.toastTimer);
  const toast = $("#toast");
  toast.textContent = message;
  toast.hidden = false;
  state.toastTimer = setTimeout(() => { toast.hidden = true; }, 2800);
}

function setCapture(status) {
  if (status !== "listening") {
    clearTimeout(state.tapTimer);
    state.tapTimer = null;
    state.shortcutKey = null;
  }
  clearTimeout(state.captureTimer);
  state.capture = status;
  state.menu = false;
  renderDock();
}

function durationFromCapture() {
  return Math.max(1, Math.round((performance.now() - state.captureStarted) / 1000));
}

function changeCapture() {
  if (state.capture === "listening") {
    const duration = durationFromCapture();
    setCapture("processing");
    announce("Transcribing demo recording.");
    state.captureTimer = setTimeout(() => {
      if (state.scenario === "silence") {
        setCapture("silence");
        announce("No speech detected.");
        state.captureTimer = setTimeout(() => setCapture("idle"), 5500);
        return;
      }
      const record = {
        id: `demo-${Date.now()}`, time: new Date().toISOString(), app: "Demo dictation", kind: "document",
        duration, text: demoLines[state.resultIndex++ % demoLines.length], audio: settings.keepAudio,
      };
      state.lastResult = record;
      if (settings.saveHistory) {
        state.records.unshift(record);
        state.selected = record.id;
        save("history", state.records);
      }
      const target = state.demoTarget;
      const editor = target?.editor;
      state.lastInserted = Boolean(editor?.isConnected);
      if (state.lastInserted) {
        const { start, end } = target;
        const spacing = start && !/\s/.test(editor.value[start - 1]) ? " " : "";
        editor.setRangeText(spacing + record.text, start, end, "end");
        state.demoDraft = editor.value;
        editor.focus();
      }
      setCapture("done");
      if (state.page === "overview") renderPage();
      if (state.page === "history") rerenderHistory();
      announce(state.lastInserted ? "Demo transcript inserted." : settings.saveHistory ? "Demo transcript saved to history." : "Demo transcript ready. Copy it from the bar menu.", true);
      state.captureTimer = setTimeout(() => setCapture("idle"), 4000);
    }, 620);
  } else if (state.capture !== "processing") {
    state.scenario = "speech";
    const editor = $("#demo-editor");
    state.demoTarget = editor ? { editor, start: editor.selectionStart, end: editor.selectionEnd } : null;
    state.captureStarted = performance.now();
    setCapture("listening");
    announce("Demo recording started. Click the bar to finish or press Escape to cancel.");
  }
}

async function chooseMode(mode) {
  if (mode === "fullscreen") {
    if (!document.fullscreenElement) {
      try {
        await document.documentElement.requestFullscreen();
      } catch {
        state.mode = "maximized";
        announce("Maximized preview. Use F11 for browser full screen.", true);
      }
    }
    if (document.fullscreenElement) state.mode = "fullscreen";
  } else {
    state.mode = mode;
    if (document.fullscreenElement) await document.exitFullscreen();
  }
  state.minimized = false;
  updateShell();
  renderDock();
}

document.addEventListener("fullscreenchange", () => {
  if (!document.fullscreenElement && state.mode === "fullscreen") {
    state.mode = "windowed";
    updateShell();
  }
});

async function copyText(text) {
  try {
    await navigator.clipboard.writeText(text);
    announce("Transcript copied.", true);
  } catch {
    const scratch = document.createElement("textarea");
    scratch.value = text;
    scratch.className = "visually-hidden";
    document.body.append(scratch);
    scratch.select();
    const copied = document.execCommand("copy");
    scratch.remove();
    if (copied) announce("Transcript copied.", true);
    else {
      openDialog("Copy transcript", `<label class="form-field">Transcript<textarea readonly>${safe(text)}</textarea></label>`, button("close-dialog", "Done", "", "primary"));
      dialog.querySelector("textarea").select();
    }
  }
}

function stopPlayback() {
  if (state.playback) clearInterval(state.playback.timer);
  state.playback = null;
}

function playPreview(id) {
  const wasPlaying = state.playback?.id === id;
  stopPlayback();
  if (wasPlaying) return rerenderHistory();
  const started = performance.now();
  state.playback = { id, timer: setInterval(() => {
    const progress = $("#playback-progress");
    if (!progress || performance.now() - started >= 4200) {
      stopPlayback();
      rerenderHistory();
    } else progress.value = (performance.now() - started) / 42;
  }, 75) };
  rerenderHistory();
}

function openDialog(title, content, actions) {
  dialog.innerHTML = `<div class="dialog-header"><h2 id="dialog-title">${title}</h2>${iconButton("close-dialog", "Close dialog", "close")}</div>
    ${content}<div class="dialog-actions">${actions}</div>`;
  if (!dialog.open) dialog.showModal();
  dialog.querySelector("[autofocus]")?.focus();
}

function closeDialog() {
  dialog.close();
  dialog.removeAttribute("data-purpose");
}

function confirmAction(title, message, action, id = "") {
  openDialog(title, `<p class="dialog-copy">${message}</p>`, button("close-dialog", "Cancel") + button(action, "Delete", "delete", "danger", `data-id="${safe(id)}"`));
}

function entryEditor(id) {
  const dictionary = state.page === "dictionary";
  const entry = state[state.page].find((item) => item.id === id);
  const noun = dictionary ? "word" : "snippet";
  openDialog(`${entry ? "Edit" : "Add"} ${noun}`, `<form id="entry-form" data-id="${safe(id)}">
    <label class="form-field">${dictionary ? "Word or name" : "Spoken phrase"}<input name="name" required autofocus maxlength="80" value="${safe(entry?.name)}"></label>
    <label class="form-field">${dictionary ? "Note (optional)" : "Expanded text"}<textarea name="detail" maxlength="4000" ${dictionary ? "" : "required"}>${safe(entry?.detail)}</textarea></label></form>`,
    button("close-dialog", "Cancel") + '<button type="submit" class="button primary" form="entry-form">Save</button>');
}

function showSetup(step = 0) {
  state.setupStep = step;
  dialog.dataset.purpose = "setup";
  const meter = `<div class="setup-meter ${state.setupTested ? "hero-wave active" : ""}">${wave()}</div>`;
  const steps = [
    ["Check your microphone", `<p class="dialog-copy">Choose the input you’ll use for dictation. The test below uses a simulated input level.</p>
      <label class="form-field">Microphone${selectSetting("microphone", "Setup microphone", [["Default microphone", "System default"], ["Microphone Array", "Microphone Array"], ["USB microphone", "USB microphone"]])}</label>${meter}${button("test-mic-level", state.setupTested ? "Test again" : "Test microphone", "mic")}`],
    ["Try your shortcut", `<p class="dialog-copy">Hold the shortcut while speaking, then release it to finish. Hands-free dictation is available from the bar.</p>
      <div class="setup-meter">${keycaps(settings.shortcut)}</div>${button("shortcut", "Change shortcut", "edit")}`],
    ["Ready to dictate", `<p class="dialog-copy">Dictate with the shortcut or click the floating bar. Your demo transcripts will appear in History.</p>`],
  ];
  const progress = `<div class="setup-progress" role="progressbar" aria-label="Setup progress" aria-valuemin="0" aria-valuemax="3" aria-valuenow="${step + 1}">${steps.map((_, index) => `<span class="${index <= step ? "active" : ""}"></span>`).join("")}</div>`;
  openDialog(steps[step][0], progress + steps[step][1],
    (step ? button("setup-back", "Back") : button("close-dialog", "Skip")) + (step === 2 ? button("finish-setup", "Done", "check", "primary") : button("setup-next", "Continue", "arrow", "primary")));
}

function shortcutDialog() {
  const inSetup = dialog.dataset.purpose === "setup";
  dialog.dataset.purpose = inSetup ? "setup-shortcut" : "shortcut";
  const choices = ["Alt + W", "Ctrl + Alt + Space", "Ctrl + Shift + Space", "Alt + Shift + Space"];
  openDialog("Change shortcut", `<label class="form-field">Push to talk${selectSetting("shortcut", "Push-to-talk shortcut", choices.map((value) => [value, value]))}</label>
    <p class="dialog-copy" style="margin-top:10px">The shortcut is simulated while this preview is focused.</p>`,
  button(inSetup ? "setup-shortcut-back" : "close-dialog", "Done", "check", "primary"));
}

function exportHistory() {
  const contents = state.records.map((record) => `${new Date(record.time).toLocaleString()} — ${record.app}\n${record.text}`).join("\n\n");
  const url = URL.createObjectURL(new Blob([contents], { type: "text/plain;charset=utf-8" }));
  const link = document.createElement("a");
  link.download = "whisper-preview-history.txt";
  link.href = url;
  link.click();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
  announce("History exported.", true);
}

const actions = {
  minimize: () => { state.minimized = true; updateShell(); renderDock(); dock.querySelector(".dock-main")?.focus(); },
  restore: () => { state.minimized = false; updateShell(); renderDock(); main.focus(); },
  maximize: () => chooseMode(["windowed", "compact"].includes(state.mode) ? "maximized" : "windowed"),
  capture: changeCapture,
  "cancel-capture": () => { setCapture("idle"); announce("Dictation cancelled.", true); },
  "dock-menu": () => {
    state.menu = !state.menu;
    renderDock();
    dock.querySelector(state.menu ? ".dock-menu button" : ".dock-main")?.focus();
  },
  "copy-last": () => state.lastResult && copyText(state.lastResult.text),
  "demo-silence": () => { state.captureStarted = performance.now(); setCapture("listening"); state.scenario = "silence"; state.captureTimer = setTimeout(changeCapture, 1200); },
  "demo-mic-error": () => { setCapture("error"); announce("Microphone unavailable in this demo state."); },
  "demo-editor": () => { go("demo"); $("#demo-editor").focus(); },
  "end-demo": () => go("overview"),
  "bar-settings": () => { state.settingsTab = "appearance"; go("settings"); },
  engine: () => { state.settingsTab = "model"; go("settings"); },
  "open-transcript": (id) => { stopPlayback(); state.selected = id; if (state.page !== "history") { state.query = ""; state.filter = "all"; go("history", true); } else rerenderHistory(); },
  "back-to-history": () => { stopPlayback(); state.selected = null; rerenderHistory(); $("#history-search")?.focus(); },
  "copy-transcript": (id) => { const record = state.records.find((item) => item.id === id); if (record) copyText(record.text); },
  "delete-transcript": (id) => confirmAction("Delete this dictation?", "This removes the saved transcript from History.", "confirm-delete-transcript", id),
  "confirm-delete-transcript": (id) => {
    stopPlayback(); state.records = state.records.filter((item) => item.id !== id); state.selected = null;
    save("history", state.records); closeDialog(); renderPage(); announce("Transcript deleted.", true);
  },
  play: playPreview,
  export: exportHistory,
  "edit-entry": entryEditor,
  "delete-entry": (id) => confirmAction("Delete this entry?", "This removes the entry from your saved list.", "confirm-delete-entry", id),
  "confirm-delete-entry": (id) => { state[state.page] = state[state.page].filter((item) => item.id !== id); save(state.page, state[state.page]); closeDialog(); renderPage(); announce("Entry deleted.", true); },
  "settings-tab": (id) => { state.settingsTab = id; renderPage(); $(`#tab-${id}`)?.focus(); },
  toggle: (_, key) => { settings[key] = !settings[key]; save("settings", settings); renderPage(); renderDock(); document.querySelector(`[data-key="${key}"]`)?.focus(); },
  "clear-history": () => confirmAction("Clear all history?", "All saved transcripts in this preview will be deleted.", "confirm-clear"),
  "confirm-clear": () => { state.records = []; state.selected = null; state.lastResult = null; save("history", state.records); closeDialog(); renderPage(); announce("History cleared.", true); },
  "close-dialog": closeDialog,
  setup: () => { state.setupTested = false; showSetup(); },
  "microphone-test": () => { setCapture("idle"); state.setupTested = false; showSetup(); },
  "setup-next": () => showSetup(Math.min(state.setupStep + 1, 2)),
  "setup-back": () => showSetup(Math.max(state.setupStep - 1, 0)),
  "test-mic-level": () => { state.setupTested = true; showSetup(); announce("Simulated mic level active."); },
  "finish-setup": () => { closeDialog(); announce("Preview setup complete.", true); },
  shortcut: shortcutDialog,
  "setup-shortcut-back": () => showSetup(1),
};

dock.addEventListener("contextmenu", (event) => {
  if (event.target.closest(".dock-main")) {
    event.preventDefault();
    actions["dock-menu"]();
  }
});

document.addEventListener("click", (event) => {
  const target = event.target.closest("button");
  if (state.menu && !event.target.closest("#dock")) { state.menu = false; renderDock(); }
  if (!target || target.disabled) return;
  if (target.dataset.mode) chooseMode(target.dataset.mode);
  else if (target.dataset.page) { state.menu = false; go(target.dataset.page); }
  else if (actions[target.dataset.action]) {
    if (state.menu && target.dataset.action !== "dock-menu") { state.menu = false; renderDock(); }
    actions[target.dataset.action](target.dataset.id || "", target.dataset.key);
  }
});

document.addEventListener("input", (event) => {
  if (event.target.id === "demo-editor") state.demoDraft = event.target.value;
  if (event.target.id !== "history-search") return;
  state.query = event.target.value;
  state.selected = null;
  stopPlayback();
  rerenderHistory();
});

document.addEventListener("change", (event) => {
  if (event.target.id === "history-filter") {
    state.filter = event.target.value;
    state.selected = null;
    stopPlayback();
    rerenderHistory();
  }
  const key = event.target.dataset.setting;
  if (!key) return;
  settings[key] = event.target.value;
  save("settings", settings);
  if (key === "retention" && settings.retention !== "forever") {
    const cutoff = Date.now() - Number(settings.retention) * 86400000;
    state.records = state.records.filter((record) => new Date(record.time).getTime() >= cutoff);
    save("history", state.records);
  }
  updateShell();
  renderDock();
  if (key === "shortcut" && state.page === "settings") renderPage();
});

document.addEventListener("submit", (event) => {
  if (event.target.id !== "entry-form") return;
  event.preventDefault();
  const data = new FormData(event.target);
  const name = data.get("name").trim();
  if (!name) return event.target.elements.name.focus();
  const id = event.target.dataset.id || `entry-${Date.now()}`;
  const entry = { id, name, detail: data.get("detail").trim() };
  const entries = state[state.page];
  const existing = entries.findIndex((item) => item.id === id);
  if (existing < 0) entries.push(entry);
  else entries[existing] = entry;
  save(state.page, entries);
  closeDialog();
  renderPage();
  announce("Entry saved.", true);
});

function matchesShortcut(event) {
  const keys = settings.shortcut.split(" + ");
  const trigger = keys.includes("W") ? "KeyW" : "Space";
  return event.code === trigger && event.ctrlKey === keys.includes("Ctrl") && event.altKey === keys.includes("Alt") && event.shiftKey === keys.includes("Shift") && !event.metaKey;
}

document.addEventListener("keydown", (event) => {
  if (event.target.matches('[role="tab"]') && ["ArrowLeft", "ArrowRight", "Home", "End"].includes(event.key)) {
    event.preventDefault();
    const index = settingsTabs.findIndex(([id]) => id === state.settingsTab);
    const next = { Home: 0, End: settingsTabs.length - 1, ArrowLeft: (index + settingsTabs.length - 1) % settingsTabs.length, ArrowRight: (index + 1) % settingsTabs.length };
    actions["settings-tab"](settingsTabs[next[event.key]][0]);
  }
  if (dialog.open) return;
  if (event.key === "Escape" && ["listening", "processing"].includes(state.capture)) {
    state.shortcutKey = null;
    actions["cancel-capture"]();
  } else if (event.key === "Escape" && state.menu) actions["dock-menu"]();
  if (matchesShortcut(event)) {
    event.preventDefault();
    if (event.repeat || state.capture === "processing") return;
    if (state.tapTimer) {
      clearTimeout(state.tapTimer);
      state.tapTimer = null;
      announce("Listening hands-free. Press the shortcut again to finish.");
    } else if (state.capture !== "listening") {
      state.shortcutKey = event.code;
      changeCapture();
    } else if (!state.shortcutKey) {
      changeCapture();
    }
  }
});

document.addEventListener("keyup", (event) => {
  if (!state.shortcutKey) return;
  const released = event.code === state.shortcutKey ||
    (event.key === "Alt" && settings.shortcut.includes("Alt")) ||
    (event.key === "Control" && settings.shortcut.includes("Ctrl")) ||
    (event.key === "Shift" && settings.shortcut.includes("Shift"));
  if (!released) return;
  state.shortcutKey = null;
  if (performance.now() - state.captureStarted >= 250) changeCapture();
  else state.tapTimer = setTimeout(() => setCapture("idle"), 360);
});

window.addEventListener("blur", () => {
  if (state.shortcutKey || state.tapTimer) actions["cancel-capture"]();
});

updateShell();
renderPage();
renderDock();
