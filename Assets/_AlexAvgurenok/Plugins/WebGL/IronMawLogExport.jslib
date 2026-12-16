// 🧾 Web playtest log: captured from the first line of the framework, streamed to Sentry while the game
// runs, and still downloadable by hand (~, or ironMawDownloadLog() in the console).
//
// Everything lives on the JS side on purpose:
//  • The console capture is installed by __postset, i.e. while the framework JS is being evaluated,
//    before main() — so engine start-up messages are included, not just what C# logs later.
//  • The hotkey, the download and the upload are plain JS — they still work after the wasm module has
//    aborted (crash, out of memory), which is exactly when the log matters most.
// Unity prints Debug.Log/LogWarning/LogError (with stack traces) to the browser console, so the
// console capture already contains the C# log; window errors, unhandled promise rejections, WebGL
// context loss, tab visibility and online/offline changes are added on top.
// C# pushes a plain-text "game state" block (IronMaw_LogExport_SetContext) every few seconds and is
// asked for a fresh one right before the download; if the module is dead, the last snapshot is used.
//
// ☁️ Upload (Sentry browser SDK shipped in StreamingAssets — no template changes, no Unity SDK in the wasm):
//  • Every captured line goes to Sentry Logs, ~5 s batches; the SDK flushes on tab hide/close, and we
//    ask it to as well. Lines captured before the SDK finished loading are queued and sent on load.
//  • window errors / unhandled rejections become Sentry issues (SDK default); Unity's console.error
//    lines become issues too, once per distinct first line. The first few issues of a page load and
//    every ~ report carry the whole log file as an attachment.
//  • Who is who: ?tester=<name> in the URL (remembered in localStorage) beats the in-game nickname;
//    installId (localStorage) is the Sentry user id, sessionId is one page load.
//  • uBlock blocks browser.sentry-cdn.com (confirmed 2026-10-11), hence the local copy of the SDK. If the
//    ingest host is blocked too, nothing is sent and the download is the only way, as before; the log
//    says so ("[LOG-UPLOAD] ..."). The fix for that is a same-site tunnel (Sentry `tunnel` option).
mergeInto(LibraryManager.library, {
  $IronMawLog: {
    startedAt: 0,         // set in install() — see the comment there
    head: [],            // first HEAD_MAX entries are kept forever (start-up)
    tail: [],            // then a ring of the latest TAIL_MAX entries
    tailStart: 0,
    dropped: 0,
    HEAD_MAX: 3000,
    TAIL_MAX: 30000,
    ENTRY_MAX_CHARS: 16000,
    repeats: {},          // collapse state per message (see add)
    lastRepeatSweep: 0,
    REPEAT_WINDOW: 10000,
    REPEAT_MAX: 3,
    recent: [],           // [time ms, level, text] of the last RECENT_MAX lines
    RECENT_MAX: 80,
    // Unity 6000.7 Web prints these three lines for EVERY AudioSource.Play into a mixer group
    // (AudioSource::CreateFMODGroups → AudioMixer::ResumeProcessing → FMOD calls that Web doesn't
    // implement); 3-16 per second in the main menu from the terminal's key clicks alone. Harmless —
    // sound plays fine — and not fixable from C# (mixer Auto Suspend off didn't help; dropping mixer
    // groups would break volumes). Dropped before the real console too: printing them costs CPU on
    // every sound. Only a per-minute count survives.
    // Built in install(): Emscripten serialises library VALUES at build time — a regex literal here
    // ships as `{}` (and its .test() then threw for every console line, so nothing was logged).
    // Also two warnings per UGS web request (Lobby fallback poll every 4 s for the whole run): the UGS SDK
    // sets User-Agent (browser ignores it) and the Unity loader cache whines about chunked responses.
    ENGINE_NOISE_SOURCE: '^(FMOD returns error code \\d+ \\((FMOD_ERR_UNIMPLEMENTED|FMOD_ERR_INVALID_HANDLE|r)\\) executing (getSystemObject|getSoftwareFormat)' +
      '|The header User-Agent is managed automatically, setting it may have no effect or result in unexpected behavior\\.' +
      '|\\[UnityCache\\] Response is served without Content-Length header\\..*' +
      // URP probes every post pass at boot; FSR and lens flares are off and stripped on purpose.
      '|Shader \'Hidden/Universal Render Pipeline/(Edge Adaptive Spatial Upsampling|LensFlareDataDriven|LensFlareScreenSpace)\' is not supported or has been stripped from the build.*)\\s*$',
    ENGINE_NOISE: null,
    // Error lines caused by the player's machine, not our code: mic denied (browser or macOS privacy) and the
    // MediaRecorder failure that follows it, Photon dropping on a lost/backgrounded connection, a pointer-lock
    // request racing an existing lock, opaque cross-origin "Script error.". Kept as WARN "[ENV]" lines in the
    // log, never Sentry issues. Built in install() for the same reason as ENGINE_NOISE.
    // getUserMedia: denied, no mic device, mic busy/blocked: all the player's machine.
    ENVIRONMENT_SOURCE: '(PhotonVoice_WebAudioMicIn_Start getUserMedia error: (NotAllowedError|NotFoundError|NotReadableError|SecurityError|AbortError|OverconstrainedError)' +
      '|WebAudioMicIn: Can\'t create MediaRecorder' +
      '|Connection lost\\. OnStatusChanged to TimeoutDisconnect' +
      '|SocketWebTcp\\.CloseCallback\\(\\)\\. Going to disconnect\\..*Error: 1006' +
      '|InUseAttributeError: Pointer is already locked' +
      '|WebSocketInvalidStateException: WebSocket is not connected' + // UGS Wire closing an already-dropped socket
      '|^Script error\\.\\s*$)',
    ENVIRONMENT: null,
    engineNoise: 0,
    engineNoiseSince: 0,
    ENGINE_NOISE_REPORT: 60000,
    context: '',
    contextAt: 0,
    beforeDownload: null, // JS wrapper around the C# callback (see IronMaw_LogExport_Install)
    lastDownloadAt: 0,
    installed: false,

    // ── Upload ──
    // Sentry 10.75.3 bundle.logs.metrics.min.js, shipped with the build under a neutral name: ad
    // blockers (uBlock/EasyPrivacy) block browser.sentry-cdn.com. The CDN stays as a fallback for a
    // build served without StreamingAssets. Same bytes, one SRI hash — bump file, URL and hash together.
    SENTRY_SRC_LOCAL: 'IronMaw/maw-runtime.js', // relative to StreamingAssets
    SENTRY_SRC: 'https://browser.sentry-cdn.com/10.75.3/bundle.logs.metrics.min.js',
    SENTRY_SRI: 'sha384-kAfD2rudqb9tabSNKxgnH3Qy4tB21oZR2Jr6DtuFTmFNykOhrTtiS+WxCc7UTq3E',
    // Public by design: a DSN can only submit events.
    SENTRY_DSN: '<REDACTED>',
    // Same-site-looking relay (Tools/LogRelay, Cloudflare Worker): the ingest host itself is on
    // EasyPrivacy. Empty = send straight to Sentry (ad-blocked browsers then send nothing).
    TUNNEL_URL: 'https://maw-relay.og-elay.workers.dev/e',
    REPORT_MESSAGE: 'Player log report (~ or \\)',
    sentry: null,         // window.Sentry once initialised; null = not (yet) uploading
    uploadFailed: false,
    // The player's answer to the reports notice (localStorage CONSENT_KEY, pushed by C# AnalyticsService):
    // -1 = not answered yet: the SDK is not loaded and lines wait in the outbox; 0 = off: nothing is uploaded
    // and the outbox is dropped; 1 = on. The ~ file download works in every state.
    CONSENT_KEY: 'ironmaw.reports',
    consent: -1,
    sentryLoading: false,
    sending: false,      // re-entrancy guard: the SDK may print to the console we are wrapping
    outbox: [],           // [level, line, text] captured before the SDK was ready
    OUTBOX_MAX: 5000,
    outboxDropped: 0,
    UPLOAD_MAX_CHARS: 8000,
    RATE_PER_SEC: 60,     // per-frame spam must not eat the monthly quota; errors bypass it
    rateSecond: 0,
    rateCount: 0,
    rateSuppressed: 0,
    uploaded: 0,
    UPLOAD_MAX_PER_PAGE: 50000,
    issueKeys: {},
    issueCount: 0,
    ISSUE_MAX: 25,
    attachmentsLeft: 3,   // automatic issues that still get the full log attached
    symbols: null,        // { "<wasm function index>": "name" } once loaded
    symbolsState: '',     // '' | 'loading' | 'done' | 'failed'
    symWait: [],          // [level, line, text] holding raw wasm frames until the symbols arrive
    STATE_LOG_INTERVAL: 60000,
    lastStateLogAt: 0,

    // ── Identity ──
    installId: '',
    sessionId: '',
    tester: '',
    identity: null,       // parsed JSON from C# (nickname, playerId, version, ...)
    identityJson: '',

    stamp: function () {
      var now = Date.now();
      var d = new Date(now);
      function p(n, w) { n = String(n); while (n.length < (w || 2)) n = '0' + n; return n; }
      return p(d.getHours()) + ':' + p(d.getMinutes()) + ':' + p(d.getSeconds()) + '.' + p(d.getMilliseconds(), 3) +
        ' +' + ((now - IronMawLog.startedAt) / 1000).toFixed(3) + 's';
    },

    describe: function (arg) {
      try {
        if (typeof arg === 'string') return arg;
        if (arg instanceof Error) return (arg.stack || (arg.name + ': ' + arg.message));
        if (arg === undefined) return 'undefined';
        if (arg === null) return 'null';
        if (typeof arg === 'object') {
          var s = JSON.stringify(arg);
          return s === undefined ? String(arg) : s;
        }
        return String(arg);
      } catch (e) {
        try { return String(arg); } catch (e2) { return '[unprintable]'; }
      }
    },

    // Collapses a message that repeats more than REPEAT_MAX times within REPEAT_WINDOW ms (digits
    // ignored): in an 18 s main-menu session, per-frame FMOD/AudioClip warnings were 1000 of 1086
    // lines. The first few copies stay, the rest become one "[REPEAT] ×N" line per window.
    add: function (level, text) {
      if (IronMawLog.isErrorLevel(level) && IronMawLog.isEnvironmentError(text)) {
        level = 'WARN';
        text = '[ENV] ' + text;
      }
      var now = Date.now();
      var key = level + '|' + text.substring(0, 200).replace(/\d+/g, '#');
      var r = IronMawLog.repeats[key];
      if (r && now - r.since > IronMawLog.REPEAT_WINDOW) { IronMawLog.reportRepeat(key, r); r = null; }
      if (!r) r = IronMawLog.repeats[key] = { since: now, count: 0, suppressed: 0, level: level, sample: text };
      if (now - IronMawLog.lastRepeatSweep > IronMawLog.REPEAT_WINDOW) IronMawLog.sweepRepeats(now);
      if (++r.count > IronMawLog.REPEAT_MAX) { r.suppressed++; return; }
      IronMawLog.addRaw(level, text);
    },

    reportRepeat: function (key, r) {
      delete IronMawLog.repeats[key];
      if (!r.suppressed) return;
      // Errors/warnings keep their level (and get a "[REPEAT]" marker so they never open an issue).
      var keepLevel = r.level === 'ERROR' || r.level === 'WARN';
      IronMawLog.addRaw(keepLevel ? r.level : 'REPEAT', (keepLevel ? '[REPEAT] ' : '') + '×' + r.suppressed +
        ' more in ' + ((Date.now() - r.since) / 1000).toFixed(0) + ' s: ' + r.sample.split('\n')[0].substring(0, 300));
    },

    isEngineNoise: function (args) {
      try {
        return args.length === 1 && typeof args[0] === 'string' && !!IronMawLog.ENGINE_NOISE && IronMawLog.ENGINE_NOISE.test(args[0]);
      } catch (e) { return false; }
    },

    isEnvironmentError: function (text) {
      try {
        return typeof text === 'string' && !!IronMawLog.ENVIRONMENT && IronMawLog.ENVIRONMENT.test(text);
      } catch (e) { return false; }
    },

    countEngineNoise: function () {
      var now = Date.now();
      if (!IronMawLog.engineNoise) IronMawLog.engineNoiseSince = now;
      IronMawLog.engineNoise++;
      if (now - IronMawLog.engineNoiseSince >= IronMawLog.ENGINE_NOISE_REPORT) IronMawLog.reportEngineNoise();
    },

    reportEngineNoise: function () {
      if (!IronMawLog.engineNoise) return;
      IronMawLog.addRaw('ENGINE-NOISE', IronMawLog.engineNoise + ' known-harmless engine lines (FMOD getSystemObject, UGS User-Agent, UnityCache Content-Length, stripped URP post shaders) dropped in the last ' +
        ((Date.now() - IronMawLog.engineNoiseSince) / 1000).toFixed(0) + ' s');
      IronMawLog.engineNoise = 0;
    },

    // Before the log is read (download, attachment, tab hide): emit pending "[REPEAT] ×N" lines now.
    flushRepeats: function () {
      IronMawLog.reportEngineNoise();
      for (var key in IronMawLog.repeats)
        if (IronMawLog.repeats[key].suppressed) IronMawLog.reportRepeat(key, IronMawLog.repeats[key]);
    },

    sweepRepeats: function (now) {
      IronMawLog.lastRepeatSweep = now;
      for (var key in IronMawLog.repeats) {
        var r = IronMawLog.repeats[key];
        if (now - r.since > IronMawLog.REPEAT_WINDOW) IronMawLog.reportRepeat(key, r);
      }
    },

    addRaw: function (level, text) {
      if (text.length > IronMawLog.ENTRY_MAX_CHARS)
        text = text.substring(0, IronMawLog.ENTRY_MAX_CHARS) + ' …[truncated ' + (text.length - IronMawLog.ENTRY_MAX_CHARS) + ' chars]';
      var line = IronMawLog.stamp() + ' [' + level + '] ' + text;
      // Last lines with real timestamps — they become the event's breadcrumbs (see beforeSend).
      IronMawLog.recent.push([Date.now(), level, text.length > 2000 ? text.substring(0, 2000) + ' …' : text]);
      if (IronMawLog.recent.length > IronMawLog.RECENT_MAX) IronMawLog.recent.shift();
      if (IronMawLog.head.length < IronMawLog.HEAD_MAX) IronMawLog.head.push(line);
      else if (IronMawLog.tail.length < IronMawLog.TAIL_MAX) IronMawLog.tail.push(line);
      else {
        IronMawLog.tail[IronMawLog.tailStart] = line;
        IronMawLog.tailStart = (IronMawLog.tailStart + 1) % IronMawLog.TAIL_MAX;
        IronMawLog.dropped++;
      }
      IronMawLog.forward(level, line, text);
    },

    // ─── Upload ──────────────────────────────────────────────────────────────

    isErrorLevel: function (level) {
      return level === 'ERROR' || level === 'WINDOW-ERROR' || level === 'UNHANDLED-REJECTION';
    },

    forward: function (level, line, text) {
      if (IronMawLog.sending || IronMawLog.uploadFailed || IronMawLog.consent === 0) return;

      var sec = Math.floor(Date.now() / 1000);
      if (sec !== IronMawLog.rateSecond) {
        var skipped = IronMawLog.rateSuppressed;
        IronMawLog.rateSecond = sec;
        IronMawLog.rateCount = 0;
        IronMawLog.rateSuppressed = 0;
        if (skipped)
          IronMawLog.enqueue('LOG-UPLOAD', IronMawLog.stamp() + ' [LOG-UPLOAD] ' + skipped +
            ' lines over ' + IronMawLog.RATE_PER_SEC + '/s were not uploaded (they are in the downloadable log)', '');
      }
      if (++IronMawLog.rateCount > IronMawLog.RATE_PER_SEC && !IronMawLog.isErrorLevel(level)) {
        IronMawLog.rateSuppressed++;
        return;
      }
      IronMawLog.enqueue(level, line, text);
    },

    enqueue: function (level, line, text) {
      // Raw wasm frames wait (in order among themselves) for the symbol file, then go out named.
      if (IronMawLog.symbolsState !== 'done' && line.indexOf('wasm-function[') >= 0 && IronMawLog.loadSymbols()) {
        IronMawLog.symWait.push([level, line, text]);
        return;
      }
      if (IronMawLog.sentry && IronMawLog.consent === 1) { IronMawLog.send(level, line, text); return; }
      if (IronMawLog.outbox.length < IronMawLog.OUTBOX_MAX) IronMawLog.outbox.push([level, line, text]);
      else IronMawLog.outboxDropped++;
    },

    send: function (level, line, text) {
      var S = IronMawLog.sentry;
      if (!S || IronMawLog.consent !== 1 || IronMawLog.uploaded >= IronMawLog.UPLOAD_MAX_PER_PAGE) return;
      IronMawLog.sending = true;
      try {
        line = IronMawLog.demangle(line);
        text = IronMawLog.demangle(text);
        if (++IronMawLog.uploaded === IronMawLog.UPLOAD_MAX_PER_PAGE)
          line = line + '\n[LOG-UPLOAD] per-page upload limit reached — the rest is only in the downloadable log';
        if (line.length > IronMawLog.UPLOAD_MAX_CHARS)
          line = line.substring(0, IronMawLog.UPLOAD_MAX_CHARS) + ' …[truncated for upload]';
        var fn = IronMawLog.isErrorLevel(level) ? 'error' : level === 'WARN' ? 'warn' : level === 'DEBUG' ? 'debug' : 'info';
        S['logger'][fn](line, { 'source': level });

        // Window errors and rejections already become issues through the SDK's own handlers.
        if (level === 'ERROR' && text && text.indexOf('[REPEAT]') !== 0) IronMawLog.captureIssue(text);
      } catch (e) { }
      finally { IronMawLog.sending = false; }
    },

    // ── Symbols ──
    // Release builds use Debug Symbols = External: function names live in Build/*.symbols.json(.br)
    // instead of the wasm (+3.3 MB for every player otherwise). Stack frames then read
    // "wasm-function[123]"; the first time one shows up we fetch the symbol file once (the same file
    // Unity's loader uses for its crash dialog, Module.symbolsUrl) and name the frames before upload.
    loadSymbols: function () {
      if (IronMawLog.symbolsState === 'loading') return true;
      if (IronMawLog.symbolsState) return false; // done or failed
      var url = Module['symbolsUrl'];
      if (!url || typeof fetch !== 'function') { IronMawLog.symbolsState = 'failed'; return false; }
      IronMawLog.symbolsState = 'loading';
      function finish(state, note) {
        IronMawLog.symbolsState = state;
        if (note) IronMawLog.add('LOG-UPLOAD', note);
        var waiting = IronMawLog.symWait;
        IronMawLog.symWait = [];
        for (var i = 0; i < waiting.length; i++) IronMawLog.enqueue(waiting[i][0], waiting[i][1], waiting[i][2]);
      }
      // Served with Content-Encoding (as the build itself must be), fetch hands back plain JSON.
      fetch(url).then(function (r) {
        if (!r.ok) throw new Error('HTTP ' + r.status);
        return r.json();
      }).then(function (map) {
        IronMawLog.symbols = map;
        finish('done', 'symbols loaded from ' + url);
      }).catch(function (e) {
        finish('failed', 'symbols could not be loaded from ' + url + ' (' + IronMawLog.describe(e) + ') — stack frames stay as wasm-function[N]');
      });
      return true;
    },

    demangle: function (text) {
      var map = IronMawLog.symbols;
      if (!map || !text || text.indexOf('wasm-function[') < 0) return text;
      return text.replace(/wasm-function\[(\d+)\]/g, function (m, n) { return map[n] ? map[n] + ' ' + m : m; });
    },

    captureIssue: function (text) {
      var key = text.split('\n')[0].substring(0, 200);
      if (IronMawLog.issueKeys[key] || IronMawLog.issueCount >= IronMawLog.ISSUE_MAX) return;
      IronMawLog.issueKeys[key] = true;
      IronMawLog.issueCount++;
      IronMawLog.sentry['captureMessage'](text.substring(0, IronMawLog.UPLOAD_MAX_CHARS), 'error');
    },

    // Called by the SDK for every issue. Everything worth reading goes INTO the event, because the
    // event JSON export leaves attachments out: game state and client facts as contexts, the last log
    // lines as breadcrumbs, the C# throw site as the culprit. The full log file is attached on top —
    // to every hotkey report and to the first few automatic issues of the page load.
    beforeSend: function (event, hint) {
      // Also stops the SDK's own window.onerror/rejection handlers once the player turned reports off.
      if (IronMawLog.consent !== 1) return null;
      try {
        var isReport = event && event['message'] === IronMawLog.REPORT_MESSAGE;
        IronMawLog.refreshContext(0);
        IronMawLog.flushRepeats();

        var contexts = event['contexts'] || (event['contexts'] = {});
        var game = IronMawLog.sections(IronMawLog.context);
        if (game) {
          game['snapshot age'] = IronMawLog.contextAt ? ((Date.now() - IronMawLog.contextAt) / 1000).toFixed(1) + ' s' : 'never';
          contexts['game'] = game;
        }
        contexts['client'] = IronMawLog.facts(IronMawLog.browserInfo());

        IronMawLog.mergeBreadcrumbs(event);

        var message = typeof event['message'] === 'string' ? event['message'] : '';
        var site = IronMawLog.throwSite(message);
        if (site) {
          event['transaction'] = site; // shown under the title instead of the page URL
          // Same exception from the same place = one issue, whatever ids/numbers the text carries.
          event['fingerprint'] = ['unity', message.split('\n')[0].replace(/\d+/g, '#').substring(0, 200), site];
        }

        if (hint && (isReport || IronMawLog.attachmentsLeft > 0)) {
          if (!isReport) IronMawLog.attachmentsLeft--;
          var list = hint['attachments'] || (hint['attachments'] = []);
          list.push({ 'filename': IronMawLog.fileName(), 'data': IronMawLog.build(), 'contentType': 'text/plain' });
        }
      } catch (e) { }
      return event;
    },

    // "-- Title --" blocks of the C# snapshot → { Title: "lines" } (one context card per section).
    sections: function (text) {
      if (!text) return null;
      var out = {}, title = 'State', buf = [];
      text.split('\n').forEach(function (l) {
        var m = l.match(/^-- (.+) --$/);
        if (m) { if (buf.length) out[title] = buf.join('\n'); title = m[1]; buf = []; }
        else if (l.trim()) buf.push(l);
      });
      if (buf.length) out[title] = buf.join('\n');
      return out;
    },

    // "Key: value" lines → { Key: "value" }.
    facts: function (text) {
      var out = {};
      text.split('\n').forEach(function (l) {
        var i = l.indexOf(': ');
        if (i > 0) out[l.substring(0, i)] = l.substring(i + 2);
      });
      return out;
    },

    // First frame of OUR code in a Unity stack trace ("  at Avgurenok.Gameplay.VoidHorizon.SetUpApproachPhase ()"
    // or "Avgurenok.Core.LogExporter:OnTestError()"), else the first managed frame. Short form: Class.Method.
    throwSite: function (text) {
      if (!text) return '';
      var frames = [];
      text.split('\n').forEach(function (l) {
        var m = l.match(/^\s+at ([\w.`<>\[\],]+)\s*\(/) || l.match(/^([\w.`<>\[\]]+):([\w`<>]+)\(/);
        if (m) frames.push(m[2] ? m[1] + '.' + m[2] : m[1]);
      });
      var noise = /^(UnityEngine\.(StackTraceUtility|DebugLogHandler|Logger|Debug)|System\.)/;
      var ours = frames.filter(function (f) { return f.indexOf('Avgurenok.') === 0; })[0];
      var any = frames.filter(function (f) { return !noise.test(f); })[0];
      var f = ours || any;
      if (!f) return '';
      var parts = f.split('.');
      return parts.length > 2 ? parts.slice(-2).join('.') : f;
    },

    // Our last log lines (real timestamps, levels) merged with the SDK's own fetch/click crumbs.
    mergeBreadcrumbs: function (event) {
      var levels = { 'ERROR': 'error', 'WINDOW-ERROR': 'error', 'UNHANDLED-REJECTION': 'error', 'WARN': 'warning', 'DEBUG': 'debug' };
      var mine = IronMawLog.recent.map(function (e) {
        return { 'timestamp': e[0] / 1000, 'category': 'log.' + e[1].toLowerCase(), 'level': levels[e[1]] || 'info', 'message': e[2] };
      });
      var theirs = event['breadcrumbs'] || [];
      if (!Array.isArray(theirs)) theirs = theirs['values'] || [];
      var all = theirs.concat(mine);
      all.sort(function (a, b) { return (a['timestamp'] || 0) - (b['timestamp'] || 0); });
      event['breadcrumbs'] = all.slice(-100);
    },

    loadSentry: function () {
      var local = '';
      try {
        var base = Module['streamingAssetsUrl'] || 'StreamingAssets';
        local = base.replace(/\/+$/, '') + '/' + IronMawLog.SENTRY_SRC_LOCAL;
      } catch (e) { }
      IronMawLog.loadScript(local || IronMawLog.SENTRY_SRC, function () {
        if (!local) { IronMawLog.failUpload('Sentry SDK failed to load from ' + IronMawLog.SENTRY_SRC + ' (ad blocker or offline?)'); return; }
        IronMawLog.add('LOG-UPLOAD', 'SDK not found at ' + local + ', trying the CDN');
        IronMawLog.loadScript(IronMawLog.SENTRY_SRC, function () {
          IronMawLog.failUpload('Sentry SDK failed to load from both ' + local + ' and the CDN (ad blocker or offline?)');
        });
      });
    },

    loadScript: function (src, onError) {
      try {
        var s = document.createElement('script');
        s.src = src;
        s.integrity = IronMawLog.SENTRY_SRI;
        s.crossOrigin = 'anonymous';
        s.async = true;
        s.onload = function () { IronMawLog.initSentry(); };
        s.onerror = onError;
        (document.head || document.documentElement).appendChild(s);
      } catch (e) { IronMawLog.failUpload('could not start: ' + IronMawLog.describe(e)); }
    },

    failUpload: function (why) {
      IronMawLog.uploadFailed = true;
      IronMawLog.outbox = [];
      IronMawLog.add('LOG-UPLOAD', why + ' — nothing is uploaded; press ~ or \\ to save the log.');
    },

    initSentry: function () {
      var S = window['Sentry'];
      if (!S || typeof S['init'] !== 'function') { IronMawLog.failUpload('Sentry SDK loaded but has no init()'); return; }
      try {
        var host = location.hostname;
        var local = !host || host === 'localhost' || host === '127.0.0.1' || host === '[::1]' || /\.(localhost|test)$/.test(host);
        S['init']({
          'dsn': IronMawLog.SENTRY_DSN,
          'tunnel': IronMawLog.TUNNEL_URL || undefined,
          'environment': local ? 'local' : 'playtest',
          // Playtest with friends: the IP gives a rough location, which helps tell people apart.
          // Revisit before the game goes public.
          'sendDefaultPii': true,
          'enableLogs': true,
          // Console breadcrumbs would duplicate the log we upload anyway.
          'integrations': function (defaults) {
            return defaults.filter(function (i) { return i['name'] !== 'Breadcrumbs'; })
              .concat([S['breadcrumbsIntegration']({ 'console': false })]);
          },
          // Browser/engine noise that is not a bug of ours (seen in the first playtests). Such lines
          // still reach the log; they just don't become issues.
          'ignoreErrors': [
            'Pointer lock cannot be acquired',          // browser refuses re-lock right after Esc
            'not valid for pointer lock',               // WrongDocumentError, same family
            'Pointer is already locked',                // InUseAttributeError: re-lock racing an existing lock
            /^Script error\.?$/,                        // opaque cross-origin error, nothing to act on
            'requestAnimationFrame for the main loop'   // Emscripten advice printed by Unity's main loop
          ],
          // Unity's local dev server streams the console to /__console — dozens of fetch crumbs per event.
          'beforeBreadcrumb': function (crumb) {
            var data = crumb && crumb['data'];
            var url = data && data['url'];
            return url && String(url).indexOf('/__console') >= 0 ? null : crumb;
          },
          'beforeSend': function (event, hint) { return IronMawLog.beforeSend(event, hint); }
        });
      } catch (e) { IronMawLog.failUpload('Sentry.init failed: ' + IronMawLog.describe(e)); return; }

      IronMawLog.sentry = S;
      IronMawLog.applyIdentity();

      var queued = IronMawLog.outbox;
      IronMawLog.outbox = [];
      for (var i = 0; i < queued.length; i++) IronMawLog.send(queued[i][0], queued[i][1], queued[i][2]);
      if (IronMawLog.outboxDropped)
        IronMawLog.add('LOG-UPLOAD', IronMawLog.outboxDropped + ' start-up lines did not fit the upload queue (they are in the downloadable log)');
      IronMawLog.add('LOG-UPLOAD', 'Uploading to Sentry as ' + IronMawLog.whoAmI() + '\n' + IronMawLog.browserInfo());
    },

    // Sends the latest game state as a log line, at most once a minute (and always when leaving).
    logState: function (force) {
      var now = Date.now();
      if (!IronMawLog.sentry || IronMawLog.consent !== 1 || !IronMawLog.context) return;
      if (!force && now - IronMawLog.lastStateLogAt < IronMawLog.STATE_LOG_INTERVAL) return;
      IronMawLog.lastStateLogAt = now;
      // Upload only: the downloadable log already has the latest snapshot in its header.
      IronMawLog.send('STATE', IronMawLog.stamp() + ' [STATE]\n' + IronMawLog.context, '');
    },

    flushUpload: function () {
      if (!IronMawLog.sentry || IronMawLog.consent !== 1) return;
      IronMawLog.flushRepeats();
      IronMawLog.logState(true);
      try { IronMawLog.sentry['flush'](2000); } catch (e) { }
    },

    // ─── Identity ────────────────────────────────────────────────────────────

    randomId: function () {
      try { if (window.crypto && crypto.randomUUID) return crypto.randomUUID(); } catch (e) { }
      return Date.now().toString(36) + '-' + Math.random().toString(36).substring(2, 12);
    },

    storageGet: function (key) {
      try { return window.localStorage.getItem(key) || ''; } catch (e) { return ''; }
    },

    storageSet: function (key, value) {
      try { window.localStorage.setItem(key, value); } catch (e) { }
    },

    cleanTester: function (name) {
      return String(name || '').replace(/[\u0000-\u001f]/g, '').trim().substring(0, 40);
    },

    initIdentity: function () {
      IronMawLog.sessionId = IronMawLog.randomId();
      IronMawLog.installId = IronMawLog.storageGet('ironmaw.installId');
      if (!IronMawLog.installId) {
        IronMawLog.installId = IronMawLog.randomId();
        IronMawLog.storageSet('ironmaw.installId', IronMawLog.installId);
      }
      var fromUrl = '';
      try { fromUrl = IronMawLog.cleanTester(new URLSearchParams(location.search).get('tester')); } catch (e) { }
      if (fromUrl) IronMawLog.storageSet('ironmaw.tester', fromUrl);
      IronMawLog.tester = fromUrl || IronMawLog.cleanTester(IronMawLog.storageGet('ironmaw.tester'));
    },

    whoAmI: function () {
      var id = IronMawLog.identity || {};
      return 'tester=' + (IronMawLog.tester || '-') +
        ' nickname=' + (id['nickname'] || '-') + (id['signed'] ? '' : ' (unsigned placeholder)') +
        ' install=' + IronMawLog.installId + ' session=' + IronMawLog.sessionId;
    },

    applyIdentity: function () {
      var S = IronMawLog.sentry;
      if (!S) return;
      var id = IronMawLog.identity || {};
      var nickname = id['nickname'] || '';
      try {
        S['setUser']({ 'id': IronMawLog.installId, 'username': IronMawLog.tester || nickname || undefined });
        var tags = {
          'tester': IronMawLog.tester || '-',
          'nickname': nickname || '-',
          'session_id': IronMawLog.sessionId,
          'player_id': id['playerId'] || '-',
          'ugs_player_id': id['ugsPlayerId'] || '-',
          'register_entry': id['register'] ? String(id['register']) : '-',
          'game_version': id['version'] || '-',
          'build': id['build'] || '-'
        };
        S['setTags'](tags);
        // Same values on every log line, so the Logs view can filter by them.
        if (typeof S['setAttributes'] === 'function') S['setAttributes'](tags);
        if (id['version']) {
          var client = S['getClient'] && S['getClient']();
          if (client) client['getOptions']()['release'] = 'ironmaw@' + id['version'];
        }
      } catch (e) { }
    },

    install: function () {
      if (IronMawLog.installed || typeof window === 'undefined') return;
      IronMawLog.installed = true;
      // Not in the object literal: Emscripten evaluates library values at BUILD time, so a
      // `startedAt: Date.now()` there froze the build's clock into every stamp. Page navigation
      // start is the meaningful zero for "+N s".
      IronMawLog.startedAt = Math.round((window.performance && performance.timeOrigin) || Date.now());
      IronMawLog.ENGINE_NOISE = new RegExp(IronMawLog.ENGINE_NOISE_SOURCE);
      IronMawLog.ENVIRONMENT = new RegExp(IronMawLog.ENVIRONMENT_SOURCE);
      IronMawLog.initIdentity();

      ['log', 'info', 'warn', 'error', 'debug'].forEach(function (level) {
        var original = console[level];
        if (typeof original !== 'function') return;
        console[level] = function () {
          if (IronMawLog.isEngineNoise(arguments)) {
            IronMawLog.countEngineNoise();
            return; // not printed, not logged — see ENGINE_NOISE
          }
          try {
            var parts = [];
            for (var i = 0; i < arguments.length; i++) parts.push(IronMawLog.describe(arguments[i]));
            IronMawLog.add(level.toUpperCase(), parts.join(' '));
          } catch (e) { }
          return original.apply(console, arguments);
        };
      });

      window.addEventListener('error', function (e) {
        var where = e.filename ? (' @ ' + e.filename + ':' + e.lineno + ':' + e.colno) : '';
        var stack = e.error && e.error.stack ? ('\n' + e.error.stack) : '';
        IronMawLog.add('WINDOW-ERROR', (e.message || 'error') + where + stack);
      }, true);
      window.addEventListener('unhandledrejection', function (e) {
        IronMawLog.add('UNHANDLED-REJECTION', IronMawLog.describe(e.reason));
      });
      document.addEventListener('visibilitychange', function () {
        IronMawLog.add('PAGE', 'visibility=' + document.visibilityState);
        // A closed tab is "hidden" first — the last chance that reliably runs.
        if (document.visibilityState === 'hidden') IronMawLog.flushUpload();
      });
      window.addEventListener('online', function () { IronMawLog.add('PAGE', 'browser went ONLINE'); });
      window.addEventListener('offline', function () { IronMawLog.add('PAGE', 'browser went OFFLINE'); });
      window.addEventListener('pagehide', function () {
        IronMawLog.add('PAGE', 'pagehide');
        IronMawLog.flushUpload();
      });

      window.addEventListener('keydown', function (e) {
        // Tilde: the physical Backquote key (the same on Windows and macOS).
        // Alternative method based on the character: on some layouts (including
        // European Mac keyboards), the key code may differ.
        var isTilde = e.code === 'Backquote' || e.key === '`' || e.key === '~';
        // Second hotkey: the physical Backslash key (e.code ignores the layout, so it works on RU too).
        // The tilde is unreachable for testers whose layout switch sits on that key.
        var isBackslash = e.code === 'Backslash';
        // Shift is allowed: on a US keyboard layout, the tilde is typed as Shift+`.
        if (!(isTilde || isBackslash) || e.ctrlKey || e.altKey || e.metaKey) return;
        // Do not intercept when the player types in the HTML field
        var t = e.target;
        if (t && (t.tagName === 'INPUT' || t.tagName === 'TEXTAREA' || t.isContentEditable)) return;
        e.preventDefault();
        e.stopPropagation();
        if (e.repeat) return;
        IronMawLog.download();
      }, true);

      // Fallback for when the hotkey can't reach the page (focus elsewhere): call from devtools.
      window.ironMawDownloadLog = function () { IronMawLog.download(); };
      // For a tester who opened the game without their ?tester= link.
      window.ironMawSetTester = function (name) {
        IronMawLog.tester = IronMawLog.cleanTester(name);
        IronMawLog.storageSet('ironmaw.tester', IronMawLog.tester);
        IronMawLog.applyIdentity();
        IronMawLog.add('IDENTITY', 'tester set to "' + IronMawLog.tester + '"');
      };

      IronMawLog.add('LOG-EXPORT', 'Log capture installed. Press ~ (tilde) or \\ (backslash) to send and download the log. ' + IronMawLog.whoAmI());
      // The answer saved last time decides the start, before C# runs: on = upload from the first line,
      // off = nothing, unanswered = hold the lines until the player answers the notice.
      var saved = IronMawLog.storageGet(IronMawLog.CONSENT_KEY);
      IronMawLog.setConsent(saved === '1' ? 1 : saved === '0' ? 0 : -1, false);
    },

    // state: 1 on, 0 off, -1 unanswered (start-up only). persist: remember it for the next page load.
    setConsent: function (state, persist) {
      var previous = IronMawLog.consent;
      IronMawLog.consent = state;
      if (persist && state >= 0) IronMawLog.storageSet(IronMawLog.CONSENT_KEY, String(state));
      if (state === 0) {
        IronMawLog.outbox = [];
        IronMawLog.symWait = [];
      }
      if (state === previous && IronMawLog.installed && previous !== -1) return;
      if (state === 1) {
        if (!IronMawLog.sentry && !IronMawLog.sentryLoading) {
          IronMawLog.sentryLoading = true;
          IronMawLog.loadSentry();
        }
        IronMawLog.add('LOG-UPLOAD', 'reports ON');
      } else if (state === 0) {
        IronMawLog.add('LOG-UPLOAD', 'reports OFF by the player: nothing is uploaded; ~ or \\ still saves the log');
      } else {
        IronMawLog.add('LOG-UPLOAD', 'reports not answered yet: holding lines until the player answers');
      }
    },

    watchCanvas: function () {
      var canvas = Module['canvas'];
      if (!canvas || canvas.ironMawLogWatched) return;
      canvas.ironMawLogWatched = true;
      canvas.addEventListener('webglcontextlost', function () { IronMawLog.add('WEBGL', 'context LOST'); }, false);
      canvas.addEventListener('webglcontextrestored', function () { IronMawLog.add('WEBGL', 'context restored'); }, false);
    },

    browserInfo: function () {
      var out = [];
      function line(k, v) { out.push(k + ': ' + v); }
      try {
        var nav = navigator;
        line('URL', location.href);
        line('Referrer', document.referrer || '-');
        line('User agent', nav.userAgent);
        line('Languages', (nav.languages || [nav.language]).join(', '));
        line('Platform', nav.platform);
        line('CPU threads', nav.hardwareConcurrency);
        line('Device memory (GB, coarse)', nav.deviceMemory !== undefined ? nav.deviceMemory : 'n/a');
        try { line('Time zone', Intl.DateTimeFormat().resolvedOptions().timeZone + ' (UTC' + (-new Date().getTimezoneOffset() / 60) + ')'); } catch (e) { }
        line('Screen', screen.width + 'x' + screen.height + ' @' + (window.devicePixelRatio || 1) + 'x, window ' + window.innerWidth + 'x' + window.innerHeight);
        line('Online', nav.onLine);
        line('Visibility', document.visibilityState);
        line('Cross-origin isolated', window.crossOriginIsolated);
        line('In iframe', window.self !== window.top);
        var c = nav.connection;
        if (c) line('Connection', 'type=' + (c.effectiveType || '?') + ' rtt=' + c.rtt + 'ms downlink=' + c.downlink + 'Mbps saveData=' + c.saveData);
        var m = performance && performance.memory;
        if (m) line('JS heap (MB)', 'used ' + (m.usedJSHeapSize / 1048576).toFixed(0) + ' / total ' + (m.totalJSHeapSize / 1048576).toFixed(0) + ' / limit ' + (m.jsHeapSizeLimit / 1048576).toFixed(0));
        if (typeof HEAP8 !== 'undefined' && HEAP8) line('Wasm heap (MB)', (HEAP8.length / 1048576).toFixed(0));
        line('Page uptime', ((Date.now() - IronMawLog.startedAt) / 1000).toFixed(1) + ' s');
        line('Identity', IronMawLog.whoAmI());
        line('Upload', IronMawLog.consent === 0 ? 'off (player turned reports off)' : IronMawLog.consent === -1 ? 'waiting for the player to answer the reports notice' : IronMawLog.sentry ? 'Sentry, ' + IronMawLog.uploaded + ' lines sent' : IronMawLog.uploadFailed ? 'failed (see LOG-UPLOAD lines)' : 'SDK not loaded yet');
      } catch (e) { line('browser info error', e); }

      try {
        var canvas = Module['canvas'];
        var gl = canvas && (canvas.getContext('webgl2') || canvas.getContext('webgl'));
        if (gl) {
          line('WebGL', gl.getParameter(gl.VERSION) + ' | ' + gl.getParameter(gl.SHADING_LANGUAGE_VERSION));
          var dbg = gl.getExtension('WEBGL_debug_renderer_info');
          if (dbg) line('GPU', gl.getParameter(dbg.UNMASKED_RENDERER_WEBGL) + ' | ' + gl.getParameter(dbg.UNMASKED_VENDOR_WEBGL));
          line('Max texture size', gl.getParameter(gl.MAX_TEXTURE_SIZE));
          line('Context lost', gl.isContextLost());
        } else {
          line('WebGL', 'no context');
        }
      } catch (e) { line('WebGL info error', e); }
      return out.join('\n');
    },

    build: function () {
      IronMawLog.flushRepeats();
      var lines = [];
      lines.push('IRON MAW web log — saved ' + new Date().toISOString());
      lines.push('');
      lines.push('===== Browser =====');
      lines.push(IronMawLog.browserInfo());
      lines.push('');
      var age = IronMawLog.contextAt ? ((Date.now() - IronMawLog.contextAt) / 1000).toFixed(1) + ' s ago' : 'never received';
      lines.push('===== Game state (from C#, ' + age + ') =====');
      lines.push(IronMawLog.context || '(no game state — the game never got far enough to report it)');
      lines.push('');
      var total = IronMawLog.head.length + IronMawLog.tail.length;
      lines.push('===== Console (' + total + ' entries' + (IronMawLog.dropped ? ', ' + IronMawLog.dropped + ' older entries dropped between start-up and the latest ' + IronMawLog.TAIL_MAX : '') + ') =====');
      for (var i = 0; i < IronMawLog.head.length; i++) lines.push(IronMawLog.demangle(IronMawLog.head[i]));
      if (IronMawLog.dropped) lines.push('… ' + IronMawLog.dropped + ' entries dropped …');
      var n = IronMawLog.tail.length;
      for (var j = 0; j < n; j++) lines.push(IronMawLog.demangle(IronMawLog.tail[(IronMawLog.tailStart + j) % n]));
      return lines.join('\n') + '\n';
    },

    fileName: function () {
      var d = new Date();
      function p(n) { return n < 10 ? '0' + n : '' + n; }
      var who = (IronMawLog.tester || (IronMawLog.identity && IronMawLog.identity['nickname']) || '').replace(/[^A-Za-z0-9Ѐ-ӿ_-]+/g, '_');
      return 'ironmaw_web_' + (who ? who + '_' : '') + d.getFullYear() + p(d.getMonth() + 1) + p(d.getDate()) + '_' + p(d.getHours()) + p(d.getMinutes()) + p(d.getSeconds()) + '.log';
    },

    // Fresh game state, if the module is still alive. After an abort this throws — keep the
    // last snapshot instead. reason: 1 = the player asked for the log (C# shows a toast), 0 = an
    // automatic issue is being sent (silent).
    refreshContext: function (reason) {
      if (!IronMawLog.beforeDownload) return;
      try { IronMawLog.beforeDownload(reason); }
      catch (e) { IronMawLog.add('LOG-EXPORT', 'game state refresh failed (module dead?): ' + IronMawLog.describe(e)); }
    },

    download: function () {
      var now = Date.now();
      if (now - IronMawLog.lastDownloadAt < 1500) return;
      IronMawLog.lastDownloadAt = now;

      IronMawLog.refreshContext(1);

      // The upload is what actually reaches the developer; the file is the fallback.
      if (IronMawLog.sentry && IronMawLog.consent === 1) {
        try {
          IronMawLog.sentry['captureMessage'](IronMawLog.REPORT_MESSAGE, 'info');
          IronMawLog.add('LOG-EXPORT', 'Log report sent to Sentry');
          IronMawLog.sentry['flush'](5000);
        } catch (e) { IronMawLog.add('LOG-EXPORT', 'report upload failed: ' + IronMawLog.describe(e)); }
      }

      var text = IronMawLog.build();
      var name = IronMawLog.fileName();
      try {
        var blob = new Blob([text], { type: 'text/plain;charset=utf-8' });
        var url = URL.createObjectURL(blob);
        var a = document.createElement('a');
        a.href = url;
        a.download = name;
        a.style.display = 'none';
        document.body.appendChild(a);
        a.click();
        setTimeout(function () { URL.revokeObjectURL(url); if (a.parentNode) a.parentNode.removeChild(a); }, 30000);
        IronMawLog.add('LOG-EXPORT', 'Log download started: ' + name + ' (' + text.length + ' chars)');
      } catch (e) {
        IronMawLog.add('LOG-EXPORT', 'download failed: ' + IronMawLog.describe(e));
        // Last resort (sandboxed iframe without allow-downloads): show the text in a new tab.
        try {
          var w = window.open('', '_blank');
          if (w) { w.document.title = name; var pre = w.document.createElement('pre'); pre.textContent = text; w.document.body.appendChild(pre); }
        } catch (e2) { }
      }
    }
  },
  $IronMawLog__postset: 'IronMawLog.install();',

  IronMaw_LogExport_Install__deps: ['$IronMawLog'],
  IronMaw_LogExport_Install: function (beforeDownloadCallback) {
    IronMawLog.install();
    IronMawLog.beforeDownload = function (reason) { {{{ makeDynCall('vi', 'beforeDownloadCallback') }}}(reason); };
    IronMawLog.watchCanvas();
  },

  // ironMawTestError() in the console: C# logs a LogError and a real (caught) NullReferenceException,
  // to check on a given build what the upload and the stack traces look like.
  IronMaw_LogExport_SetTestHook__deps: ['$IronMawLog'],
  IronMaw_LogExport_SetTestHook: function (testCallback) {
    window.ironMawTestError = function () { {{{ makeDynCall('v', 'testCallback') }}}(); };
  },

  IronMaw_LogExport_SetContext__deps: ['$IronMawLog'],
  IronMaw_LogExport_SetContext: function (textPtr) {
    IronMawLog.context = UTF8ToString(textPtr);
    IronMawLog.contextAt = Date.now();
    IronMawLog.logState(false);
  },

  // JSON from C#: who is playing, as far as the game knows. Applied (and logged) only on change.
  IronMaw_LogExport_SetIdentity__deps: ['$IronMawLog'],
  IronMaw_LogExport_SetIdentity: function (jsonPtr) {
    var json = UTF8ToString(jsonPtr);
    if (json === IronMawLog.identityJson) return;
    try { IronMawLog.identity = JSON.parse(json); } catch (e) { return; }
    IronMawLog.identityJson = json;
    IronMawLog.applyIdentity();
    IronMawLog.add('IDENTITY', IronMawLog.whoAmI() + ' | ' + json);
  },

  IronMaw_LogExport_IsUploading__deps: ['$IronMawLog'],
  IronMaw_LogExport_IsUploading: function () {
    return IronMawLog.sentry && IronMawLog.consent === 1 ? 1 : 0;
  },

  // 1 = the player allows reports, 0 = not. Saved for the next page load.
  IronMaw_LogExport_SetConsent__deps: ['$IronMawLog'],
  IronMaw_LogExport_SetConsent: function (granted) {
    IronMawLog.setConsent(granted ? 1 : 0, true);
  },

  IronMaw_LogExport_Download__deps: ['$IronMawLog'],
  IronMaw_LogExport_Download: function () {
    IronMawLog.download();
  }
});
