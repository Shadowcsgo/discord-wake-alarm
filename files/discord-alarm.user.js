// ==UserScript==
// @name         Discord wake alarm
// @namespace    discord-wake-alarm
// @version      3.0
// @description  Rings your phone and PC when chosen people ping you or join a call on Discord
// @match        https://discord.com/*
// @inject-into  content
// @noframes
// @grant        GM_xmlhttpRequest
// @grant        GM_getValue
// @grant        GM_setValue
// @grant        GM_registerMenuCommand
// @connect      ntfy.sh
// @connect      127.0.0.1
// ==/UserScript==

// ---- Settings: the alarm fills these in from SETTINGS.txt ----
const SERVER = "{{SERVER}}";
const TEXT_CHANNELS = [{{TEXT_CHANNELS}}];
const VOICE_CHANNELS = [{{VOICE_CHANNELS}}];
const PEOPLE = [{{PEOPLE}}];
const RING_WHEN_I_AM_IN_THE_CALL = true;
const NTFY_SERVER = "https://ntfy.sh";
const NTFY_TOPIC = "{{TOPIC}}"; // keep private: anyone with it can ring you
const ALARM_WINDOW = "http://127.0.0.1:{{PORT}}/{{TOPIC}}"; // the alarm window on this PC
// ---------------------------------------------------

const MAX_AGE_MS = 10 * 60 * 1000; // after a reload, still ring for pings this recent
const RELOAD_MS = 60 * 1000; // someone in the call this recently was already there before a page reload
const SETTLE_MS = 10 * 1000; // how long that check applies after the page starts
const RING_GAP_MS = 60 * 1000; // after a ring, the same person joining again this soon is the same check
const RETRY_MS = 5 * 1000;
const REPORT_MS = 5 * 1000; // the alarm window rings if good reports stop for 90 s
const SIREN_MS = 10 * 60 * 1000;
const DISCORD_EPOCH = 1420070400000n;

const page = document.wrappedJSObject.defaultView; // Discord's own window
const onPage = (fn) => exportFunction(fn, page); // Firefox only lets the page call functions passed this way
const busy = new Set();
const inCallNow = new Set(); // "channel/person" for each watched person in a watched call
const lastRing = {};
let lastSeenInCall = null; // read when this tab starts watching
let watchingSince = 0;
let stores = null;
let active = false; // only one Discord tab rings
let lastError = "";
let lastSave = 0;
let lastReport = 0;
let windowOpen = null; // whether the alarm window answered last time
let pageSiren = null;

// ---- Sending ----

function send(title, body, link, done) {
  GM_xmlhttpRequest({
    method: "POST",
    url: NTFY_SERVER,
    headers: { "Content-Type": "application/json" },
    data: JSON.stringify({
      topic: NTFY_TOPIC,
      title,
      message: body,
      priority: 5, // max: the only level ntfy keeps ringing for
      tags: ["rotating_light"],
      click: link,
    }),
    timeout: 10000,
    onload: (r) => done(r.status >= 200 && r.status < 300 ? "" : `ntfy error ${r.status}`),
    onerror: () => done("no connection"),
    ontimeout: () => done("timed out"),
  });
}

// Talks to the alarm window. It never leaves this PC.
function tellWindow(path, body, done) {
  const answer = (reply) => {
    windowOpen = reply !== null;
    done(reply);
    updateBadge();
  };
  GM_xmlhttpRequest({
    method: "POST",
    url: `${ALARM_WINDOW}/${path}`,
    data: body,
    timeout: 4000,
    onload: (r) => answer(r.status === 200 ? r.responseText : null),
    onerror: () => answer(null),
    ontimeout: () => answer(null),
  });
}

function ringPc(title) {
  tellWindow("ring", title, (reply) => reply === null && startPageSiren());
}

// Backup for when the alarm window is closed or blocked: this tab makes the noise itself.
function startPageSiren() {
  if (pageSiren) return;
  const audio = new AudioContext();
  const tone = new OscillatorNode(audio, { type: "square", frequency: 2700 });
  const wobble = new OscillatorNode(audio, { type: "square", frequency: 4 });
  const width = new GainNode(audio, { gain: 400 });
  wobble.connect(width).connect(tone.frequency);
  tone.connect(audio.destination);
  tone.start();
  wobble.start();
  pageSiren = { audio, timer: setTimeout(stopPageSiren, SIREN_MS) };
  updateBadge();
}

function stopPageSiren() {
  clearTimeout(pageSiren?.timer);
  pageSiren?.audio.close();
  pageSiren = null;
  updateBadge();
}

function alarm(key, title, link) {
  if (busy.has(key) || GM_getValue("rung", []).includes(key)) return;
  busy.add(key);
  ringPc(title);
  const started = Date.now();
  const attempt = () =>
    // Message text is left out because ntfy.sh is a public relay.
    send(title, "Tap to open it in Discord", link, (error) => {
      lastError = error;
      if (error && Date.now() - started < MAX_AGE_MS) {
        setTimeout(attempt, RETRY_MS);
      } else {
        if (!error) GM_setValue("rung", [...GM_getValue("rung", []), key].slice(-100));
        busy.delete(key);
      }
      updateBadge();
    });
  attempt();
}

// ---- Discord's data: who is in a call, and every new message in any channel ----

function findStores() {
  const chunks = page.webpackChunkdiscord_app;
  if (!chunks) return null;
  const loaders = []; // Discord runs more than one module loader; each one calls back
  const entry = [[`alarm-${Date.now()}`], {}, (r) => void loaders.push(r.wrappedJSObject ?? r)];
  chunks.push(cloneInto(entry, page, { cloneFunctions: true }));
  chunks.pop();
  const wanted = {
    VoiceStateStore: null,
    UserStore: null,
    GuildMemberStore: null,
    ChannelStore: null,
    GatewayConnectionStore: null,
  };
  let missing = Object.keys(wanted).length;
  for (const module of loaders.flatMap((loader) => Object.values(loader.c ?? {}))) {
    const exports = module?.exports;
    if (!exports || typeof exports !== "object" || exports === page) continue;
    for (const key of Object.keys(exports)) {
      try {
        const name = exports[key]?.constructor?.displayName;
        if (Object.hasOwn(wanted, name) && !wanted[name]) {
          wanted[name] = exports[key];
          if (--missing === 0) return wanted;
        }
      } catch {} // some exports refuse to be read
    }
  }
  const { GatewayConnectionStore, ...needed } = wanted; // the alarm can do without this one
  return Object.values(needed).every(Boolean) ? wanted : null;
}

function connect() {
  const found = findStores();
  const dispatcher = found?.VoiceStateStore._dispatcher;
  if (!dispatcher) return;
  const on = (type, handler) =>
    dispatcher.subscribe(
      type,
      onPage((event) => {
        try {
          handler(event.wrappedJSObject ?? event);
        } catch (error) {
          console.error("Discord alarm:", error);
        }
      })
    );
  on("MESSAGE_CREATE", (event) => active && checkNewMessage(event.message));
  on("VOICE_STATE_UPDATES", (event) => {
    checkVoiceUpdates(Array.from(event.voiceStates ?? []));
    setTimeout(checkCalls, 0);
  });
  stores = found;
}

function linkTo(channelId, messageId) {
  const guild = stores?.ChannelStore.getChannel(channelId)?.guild_id ?? location.pathname.split("/")[2];
  return guild
    ? `https://discord.com/channels/${[guild, channelId, messageId].filter(Boolean).join("/")}`
    : "https://discord.com/app";
}

const nameOf = (user, fallback) => String(user?.global_name || user?.globalName || user?.username || fallback);

function ping(message) {
  alarm(message.id, `${nameOf(message.author, "Someone")} pinged you`, linkTo(message.channel_id, message.id));
}

const isWatched = (m) => TEXT_CHANNELS.includes(m.channel_id) && PEOPLE.includes(m.author?.id);

function checkNewMessage(m) {
  if (!isWatched(m)) return;
  const me = stores.UserStore.getCurrentUser()?.id;
  const guild = stores.ChannelStore.getChannel(m.channel_id)?.guild_id;
  const myRoles = Array.from(stores.GuildMemberStore.getMember(guild, me)?.roles ?? []);
  const pingsMe =
    m.mention_everyone ||
    Array.from(m.mentions ?? []).some((user) => user.id === me) ||
    Array.from(m.mention_roles ?? []).some((role) => myRoles.includes(role));
  if (pingsMe) ping(m);
}

function startWatching() {
  if (!active || !stores?.UserStore.getCurrentUser()) return false;
  if (!watchingSince) {
    watchingSince = Date.now();
    lastSeenInCall = GM_getValue("lastSeenInCall", {});
  }
  return true;
}

// Reads each update itself, so a join counts even if the person leaves a second later.
function checkVoiceUpdates(states) {
  if (!startWatching()) return;
  for (const { userId, channelId, oldChannelId } of states) {
    if (!PEOPLE.includes(userId)) continue;
    for (const channel of VOICE_CHANNELS) {
      if (channelId === channel || oldChannelId === channel) arrived(channel, [userId]);
      if (channelId !== channel && oldChannelId === channel) left(channel, userId);
    }
  }
}

// Compares the call with the last look, in case an update was missed.
function checkCalls() {
  if (!startWatching()) return;
  for (const channel of VOICE_CHANNELS) {
    const inCall = Object.keys(stores.VoiceStateStore.getVoiceStatesForChannel(channel) ?? {});
    arrived(channel, PEOPLE.filter((id) => inCall.includes(id)));
    for (const id of PEOPLE) if (!inCall.includes(id)) left(channel, id);
  }
}

function arrived(channel, ids) {
  const now = Date.now();
  const joined = ids.filter((id) => {
    const key = `${channel}/${id}`;
    const isNew = !inCallNow.has(key);
    const wasThereBeforeReload =
      now - watchingSince < SETTLE_MS && watchingSince - (lastSeenInCall[key] ?? 0) < RELOAD_MS;
    inCallNow.add(key);
    if (!isNew || wasThereBeforeReload || now - (lastRing[key] ?? 0) < RING_GAP_MS) return false;
    lastRing[key] = now;
    return true;
  });
  for (const id of ids) lastSeenInCall[`${channel}/${id}`] = now;
  if (ids.length && (joined.length || now - lastSave > 15000)) {
    lastSave = now;
    GM_setValue("lastSeenInCall", lastSeenInCall); // so a page reload doesn't ring again
  }
  const me = stores.UserStore.getCurrentUser().id;
  const iAmIn = Object.hasOwn(stores.VoiceStateStore.getVoiceStatesForChannel(channel) ?? {}, me);
  if (joined.length && (RING_WHEN_I_AM_IN_THE_CALL || !iAmIn)) {
    const names = joined.map((id) => nameOf(stores.UserStore.getUser(id), "Someone"));
    alarm(`call/${channel}/${joined}/${now}`, `${names.join(" and ")} joined the call`, linkTo(channel));
  }
}

function left(channel, id) {
  const key = `${channel}/${id}`;
  if (!inCallNow.delete(key)) return;
  delete lastSeenInCall[key]; // coming back is a new join, even right after a reload
  GM_setValue("lastSeenInCall", lastSeenInCall);
}

// ---- The open channel's rows: catches pings that arrived while the page was reloading ----

// Discord keeps each row's message in React's data on the row.
function readRow(row) {
  const node = row.wrappedJSObject;
  const key = Object.keys(node).find((k) => k.startsWith("__reactFiber$"));
  if (!key) return null;
  const messageOf = (fiber) => {
    const m = fiber.memoizedProps?.message;
    return m?.id && m.author?.id && m.channel_id && (!row.id || row.id.includes(m.id)) ? m : null;
  };
  for (let f = node[key], i = 0; f && i < 15; f = f.return, i++) {
    const m = messageOf(f);
    if (m) return m;
  }
  const queue = [node[key].child];
  for (let i = 0; i < queue.length && i < 200; i++) {
    const f = queue[i];
    if (!f) continue;
    const m = messageOf(f);
    if (m) return m;
    queue.push(f.child, f.sibling);
  }
  return null;
}

const sentAt = (id) => Number((BigInt(id) >> 22n) + DISCORD_EPOCH);
const onWatchedChannel = () => TEXT_CHANNELS.includes(location.pathname.split("/")[3]);

function checkRows() {
  if (!active || !onWatchedChannel()) return;
  for (const row of [...document.querySelectorAll('li[class*="messageListItem"], li[id^="chat-messages-"]')].slice(-50)) {
    const m = readRow(row);
    if (m && isWatched(m) && m.mentioned === true && Date.now() - sentAt(m.id) < MAX_AGE_MS) ping(m);
  }
}

// ---- Reports to the alarm window, which rings when they stop ----

function whatIsWrong() {
  if (!stores?.UserStore.getCurrentUser()) return "Discord is loading, or logged out in Firefox.";
  if (stores.GatewayConnectionStore?.isConnected() === false) return "Discord lost its connection. Check the internet.";
  if (!VOICE_CHANNELS.every((id) => stores.ChannelStore.getChannel(id))) return "This Discord account can't see a voice channel in SETTINGS.txt.";
  if (location.pathname.split("/")[2] !== SERVER) return "Go back to the watched server in the Firefox Discord tab.";
  return "";
}

function report() {
  if (!active || Date.now() - lastReport < REPORT_MS - 500) return;
  lastReport = Date.now();
  tellWindow("report", whatIsWrong(), (reply) => reply === "test" && testAlarm());
}

function testAlarm() {
  ringPc("Test alarm");
  send("Test alarm", "Your phone and PC should keep ringing.", "https://discord.com/app", (error) => {
    lastError = error;
    updateBadge();
  });
}

// ---- Status label and main loop ----

const badge = document.createElement("div");
badge.style.cssText =
  "position:fixed;right:12px;bottom:4px;z-index:9999;padding:2px 8px;border-radius:4px;" +
  "font:600 11px/16px system-ui,sans-serif;color:#fff";
badge.addEventListener("click", stopPageSiren);

function updateBadge() {
  const wrong = whatIsWrong();
  const [text, color] = pageSiren
    ? ["ALARM: click here to stop", "#b3261e"]
    : lastError
      ? [`Phone alert failed: ${lastError}`, "#b3261e"]
      : !active
        ? ["Alarm on in another Discord tab", "#1f7a3d"]
        : !stores && performance.now() < 30000
          ? ["Alarm starting", "#8a5a00"]
          : !stores && location.pathname.startsWith("/channels/")
            ? ["Alarm broken: can't read Discord", "#b3261e"]
            : wrong
              ? [`Alarm not watching: ${wrong}`, "#b3261e"]
              : windowOpen === false
                ? ["Alarm window is closed: open START ALARM", "#b3261e"]
                : ["Alarm on: pings and calls", "#1f7a3d"];
  const size = pageSiren ? "700 28px/64px system-ui,sans-serif" : "600 11px/16px system-ui,sans-serif";
  if (badge.dataset.size !== size) {
    badge.dataset.size = size;
    badge.style.font = size;
  }
  badge.style.pointerEvents = pageSiren ? "auto" : "none";
  badge.style.cursor = "pointer";
  if (!badge.isConnected) document.body.append(badge);
  if (badge.textContent !== text) badge.textContent = text;
  badge.style.background = color;
}

function check() {
  try {
    if (!stores) connect();
    checkCalls();
    checkRows();
  } catch (error) {
    console.error("Discord alarm:", error);
  }
  report();
  updateBadge();
}

let queued = false;
new MutationObserver((changes) => {
  if (queued || changes.every((c) => badge.contains(c.target))) return;
  queued = true;
  setTimeout(() => {
    queued = false;
    checkRows();
  }, 200);
}).observe(document.documentElement, { childList: true, subtree: true });

setInterval(check, 3000);

// The first Discord tab holds this lock; when it closes, the next one takes over.
page.navigator.locks
  .request(
    "discord-wake-alarm",
    onPage(() => {
      active = true;
      check();
      return new page.Promise(onPage(() => {})); // never resolves: hold the lock until the tab closes
    })
  )
  .catch(
    onPage((error) => {
      console.error("Discord alarm:", error);
      active = true;
    })
  );

GM_registerMenuCommand("Test the alarm (phone and PC)", testAlarm);
