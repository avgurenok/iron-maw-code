// IRON MAW — web mirror of the AudioMixer effects (see WebAudioMixerMirror.cs).
//
// Unity's Web audio backend (PlaybackEngines/WebGLSupport/BuildTools/lib/Audio.js) plays every channel
// as  source -> [dry | wet->panner] -> channel.gain -> audioContext.destination  and applies only mixer
// GROUP VOLUMES (folded into channel.gain by native code). This library re-routes each channel's gain
// node into our own graph instead of the destination:
//
//   channel.gain -> [per-channel lowpass] -> bus -> ... -> masterIn
//   buses:  sfx(lp) -> world(lp) ; trainAmbient(hp,lp) -> world ; world -> master ; void(lp) ; ui(lp)
//   master: masterIn -> compressor -> makeup-comp -> lowpass -> waveshaper -+-> dry ------+-> destination
//                                                                          +-> convolver -> wet -+
//
// Which bus a channel belongs to is not known to Audio.js. C# encodes it (plus a low-pass level) in the
// low bits of AudioSource.spatialBlend (WebAudioSourceTag.cs); we wrap channel.set3D, decode, and pass
// the clean value on. Everything is defensive: if Audio.js internals change, Init returns -1 and Unity's
// own routing stays untouched.
mergeInto(LibraryManager.library, {

    $IronMawWebAudioFx_G: {
        ready: false,
        ctx: null,
        EPS: 1 / 131072,      // 2^-17, WebAudioSourceTag.EPSILON
        GRID: 64,
        MAX_CODE: 64,
        CUTOFFS: [0, 5000, 3000, 2000, 1400, 1000, 700, 400], // WebAudioSourceTag.Cutoffs
        BUS_COUNT: 6,
        buses: null,          // index = WebAudioBus
        master: null,
        stats: { channels: 0, tagged: 0, pitchWarnings: 0, lofiClips: 0, lofiMs: 0, lofiFailed: 0 },
        forcedRate: 0,

        // ---- Desktop sample-rate emulation ("lo-fi") ----
        // WebGL forces every clip to AAC 44.1 kHz and ignores the import sample rate. Desktop plays the
        // 11025 Hz import through FMOD's linear interpolation: band-limited, with soft mirror images above
        // Nyquist — the retro grit. Every clip Unity decodes is re-made that way once, in a Worker, before
        // Unity sees the buffer (native code waits on JS_Sound_GetLoadState, so a later callback is safe).
        // Rates come from C# (WebAudioMixerProfileSO.LofiConfig); clips decoded earlier wait for them.
        // A/B in the browser: add ?lofi=0 to the page URL.
        lofi: { off: false, cfg: null, waiting: [], waitTimer: 0, worker: null, jobs: {}, nextId: 1, sync: null },

        LOFI_DSP: [
            'var IMKC = {};',
            'function imI0(x) { var s = 1, t = 1; for (var k = 1; k < 40; k++) { var h = x / (2 * k); t *= h * h; s += t; if (t < 1e-12 * s) break; } return s; }',
            // Kaiser-windowed sinc low-pass at 0.45 * rate, P fractional phases of 2H taps, unity DC gain.
            'function imKernels(sr, rate) {',
            '  var key = sr + ":" + rate; if (IMKC[key]) return IMKC[key];',
            '  var H = 48, P = (sr % rate === 0) ? 1 : 64, beta = 6, ib = imI0(beta), fc = 0.45 * rate / sr;',
            '  var k = new Float32Array(P * 2 * H);',
            '  for (var p = 0; p < P; p++) {',
            '    var frac = p / P, sum = 0, o = p * 2 * H;',
            '    for (var j = 0; j < 2 * H; j++) {',
            '      var d = j - H + 1 - frac, r = d / H;',
            '      var w = Math.abs(r) >= 1 ? 0 : imI0(beta * Math.sqrt(1 - r * r)) / ib;',
            '      var s = d === 0 ? 2 * fc : Math.sin(2 * Math.PI * fc * d) / (Math.PI * d);',
            '      k[o + j] = s * w; sum += s * w;',
            '    }',
            '    for (var j2 = 0; j2 < 2 * H; j2++) k[o + j2] /= sum;',
            '  }',
            '  return IMKC[key] = { k: k, H: H, P: P };',
            '}',
            // Band-limit and decimate to rate, then rebuild sr with LINEAR interpolation, like FMOD playing a low-rate clip.
            'function imLofi(x, sr, rate) {',
            '  var K = imKernels(sr, rate), k = K.k, H = K.H, P = K.P, T = 2 * H;',
            '  var N = x.length, step = sr / rate, M = Math.floor((N - 1) / step) + 2, v = new Float32Array(M);',
            '  for (var m = 0; m < M; m++) {',
            '    var t = m * step, it = Math.floor(t), p = Math.round((t - it) * P);',
            '    if (p === P) { p = 0; it++; }',
            '    var base = it - H + 1, o = p * T, acc = 0;',
            '    if (base >= 0 && base + T <= N) { for (var j = 0; j < T; j++) acc += x[base + j] * k[o + j]; }',
            '    else { for (var j3 = 0; j3 < T; j3++) { var i = base + j3; if (i >= 0 && i < N) acc += x[i] * k[o + j3]; } }',
            '    v[m] = acc;',
            '  }',
            '  var inv = rate / sr;',
            '  for (var n = 0; n < N; n++) { var u = n * inv, a = Math.floor(u), f = u - a; x[n] = v[a] + (v[a + 1] - v[a]) * f; }',
            '}',
        ].join('\n'),

        LOFI_WORKER: [
            'onmessage = function (e) {',
            '  var d = e.data, t0 = Date.now();',
            '  try { for (var c = 0; c < d.chans.length; c++) imLofi(d.chans[c], d.sr, d.rate); }',
            '  catch (err) { postMessage({ id: d.id, error: String(err) }); return; }',
            '  postMessage({ id: d.id, chans: d.chans, ms: Date.now() - t0 }, d.chans.map(function (a) { return a.buffer; }));',
            '};',
        ].join('\n'),

        // Wraps the decode of Unity's own context (callback form is what Audio.js uses; promise form for safety).
        lofiWrap: function (ctx) {
            const G = IronMawWebAudioFx_G, L = G.lofi;
            try { L.off = /[?&]lofi=0(&|$)/.test(window.location.search); } catch (e) { }
            if (L.off || !ctx || typeof ctx.decodeAudioData !== 'function') return;
            const orig = ctx.decodeAudioData;
            ctx.decodeAudioData = function (data, ok, err) {
                if (typeof ok !== 'function')
                    return orig.call(ctx, data).then(function (buf) {
                        return new Promise(function (res) { G.lofiProcess(buf, function () { res(buf); }); });
                    });
                return orig.call(ctx, data, function (buf) { G.lofiProcess(buf, function () { ok(buf); }); }, err);
            };
        },

        lofiConfigure: function (text) {
            const G = IronMawWebAudioFx_G, L = G.lofi;
            const parts = String(text || '').split(';');
            const cfg = { def: parseInt(parts[0], 10) || 0, ex: [] };
            (parts[1] || '').split(',').forEach(function (pair) {
                const kv = pair.split(':');
                if (kv.length === 2) cfg.ex.push({ s: parseFloat(kv[0]), r: parseInt(kv[1], 10) || 0 });
            });
            L.cfg = cfg;
            if (L.waitTimer) { clearTimeout(L.waitTimer); L.waitTimer = 0; }
            const waiting = L.waiting; L.waiting = [];
            waiting.forEach(function (w) { G.lofiProcess(w[0], w[1]); });
        },

        lofiRate: function (buf) {
            const cfg = IronMawWebAudioFx_G.lofi.cfg;
            let rate = cfg.def, bestDiff = 0.25;
            for (let i = 0; i < cfg.ex.length; i++) {
                const diff = Math.abs(cfg.ex[i].s - buf.duration);
                if (diff <= bestDiff) { bestDiff = diff; rate = cfg.ex[i].r; }
            }
            return rate;
        },

        lofiWorker: function () {
            const G = IronMawWebAudioFx_G, L = G.lofi;
            if (L.worker !== null) return L.worker;
            try {
                const url = URL.createObjectURL(new Blob([G.LOFI_DSP + '\n' + G.LOFI_WORKER], { type: 'application/javascript' }));
                const w = new Worker(url);
                w.onmessage = function (e) { G.lofiFinish(e.data); };
                w.onerror = function (e) {
                    console.warn('[IronMaw] Web audio lo-fi worker failed (' + (e && e.message) + '); clips play unprocessed.');
                    L.worker = false;
                    for (const id in L.jobs) G.lofiFinish({ id: id, error: 'worker' });
                };
                L.worker = w;
            } catch (e) {
                console.warn('[IronMaw] Web audio lo-fi: no Worker (' + e + '), processing on the main thread.');
                L.worker = false;
            }
            return L.worker;
        },

        lofiFinish: function (msg) {
            const G = IronMawWebAudioFx_G, L = G.lofi;
            const job = L.jobs[msg.id];
            if (!job) return;
            delete L.jobs[msg.id];
            if (msg.chans) {
                for (let c = 0; c < msg.chans.length; c++) job.buf.getChannelData(c).set(msg.chans[c]);
                G.stats.lofiClips++;
                G.stats.lofiMs += msg.ms || 0;
            } else {
                G.stats.lofiFailed++;
                if (G.stats.lofiFailed === 1) console.warn('[IronMaw] Web audio lo-fi failed on a clip: ' + msg.error);
            }
            job.done();
        },

        lofiProcess: function (buf, done) {
            const G = IronMawWebAudioFx_G, L = G.lofi;
            try {
                if (!L.cfg) {
                    // Clips decoded before the C# table arrive wait for it; never longer than 5 s (then default).
                    L.waiting.push([buf, done]);
                    if (!L.waitTimer) L.waitTimer = setTimeout(function () {
                        L.waitTimer = 0;
                        if (!L.cfg) { console.warn('[IronMaw] Web audio lo-fi: no rate table from C#, using 11025 Hz.'); G.lofiConfigure('11025;'); }
                    }, 5000);
                    return;
                }
                const rate = G.lofiRate(buf), sr = buf.sampleRate;
                if (!(rate > 0) || rate >= sr * 0.9 || !buf.length) { done(); return; }

                const chans = [];
                for (let c = 0; c < buf.numberOfChannels; c++) chans.push(buf.getChannelData(c).slice());
                const w = G.lofiWorker();
                if (w) {
                    const id = L.nextId++;
                    L.jobs[id] = { buf: buf, done: done };
                    w.postMessage({ id: id, sr: sr, rate: rate, chans: chans }, chans.map(function (a) { return a.buffer; }));
                    // A stuck worker must not keep a clip silent forever.
                    setTimeout(function () { if (L.jobs[id]) G.lofiFinish({ id: id, error: 'timeout' }); }, 15000);
                    return;
                }
                if (!L.sync) L.sync = new Function(G.LOFI_DSP + '\nreturn imLofi;')();
                const t0 = performance.now();
                for (let c = 0; c < chans.length; c++) { L.sync(chans[c], sr, rate); buf.getChannelData(c).set(chans[c]); }
                G.stats.lofiClips++;
                G.stats.lofiMs += performance.now() - t0;
            } catch (e) {
                G.stats.lofiFailed++;
                if (G.stats.lofiFailed === 1) console.warn('[IronMaw] Web audio lo-fi failed: ' + e);
            }
            done();
        },
        lastPitchWarn: 0,
        reverb: { active: false, decay: 0, conv: null, offTimer: 0 },

        decode: function (v) {
            const G = IronMawWebAudioFx_G;
            if (v > 1 - (G.MAX_CODE + 8) * G.EPS) {
                const c = Math.round((1 - v) / G.EPS);
                if (c >= 1 && c <= G.MAX_CODE) return { code: c, clean: 1 };
                return { code: 0, clean: v };
            }
            const q = Math.floor(v * G.GRID) / G.GRID;
            const rest = (v - q) / G.EPS;
            const r = Math.round(rest);
            if (r >= 1 && r <= G.MAX_CODE && Math.abs(rest - r) < 0.25) return { code: r, clean: q };
            return { code: 0, clean: v };
        },

        filter: function (type, hz) {
            const f = IronMawWebAudioFx_G.ctx.createBiquadFilter();
            f.type = type;
            f.frequency.value = hz;
            f.Q.value = 0.5; // FMOD "Simple" filters have no resonance — keep the knee soft
            return f;
        },

        setHz: function (param, hz, tc) {
            const ctx = IronMawWebAudioFx_G.ctx;
            const v = Math.max(10, Math.min(hz, ctx.sampleRate * 0.5 - 1));
            if (tc > 0) param.setTargetAtTime(v, ctx.currentTime, tc);
            else param.setValueAtTime(v, ctx.currentTime);
        },

        setGain: function (param, g, tc) {
            const ctx = IronMawWebAudioFx_G.ctx;
            if (tc > 0) param.setTargetAtTime(g, ctx.currentTime, tc);
            else param.setValueAtTime(g, ctx.currentTime);
        },

        mbToGain: function (mb) { return mb <= -9999 ? 0 : Math.pow(10, mb / 2000); },

        build: function () {
            const G = IronMawWebAudioFx_G;
            const ctx = G.ctx;

            const m = {};
            m.input = ctx.createGain();
            m.comp = ctx.createDynamicsCompressor();
            m.comp.knee.value = 0;
            m.comp.ratio.value = 2.5; // FMOD compressor default; Unity doesn't expose the ratio
            m.makeup = ctx.createGain();
            m.lowpass = G.filter('lowpass', 22000);
            m.shaper = ctx.createWaveShaper();
            m.shaper.oversample = 'none'; // low-spec laptops first; the mixer's levels are mild
            m.dry = ctx.createGain();
            m.wet = ctx.createGain();
            m.wet.gain.value = 0;
            m.out = ctx.createGain();

            m.input.connect(m.comp).connect(m.makeup).connect(m.lowpass).connect(m.shaper);
            m.shaper.connect(m.dry).connect(m.out);
            m.wet.connect(m.out);
            m.out.connect(ctx.destination);
            G.master = m;

            const b = new Array(G.BUS_COUNT);
            b[0] = { input: m.input };                                             // Master
            const world = G.filter('lowpass', 22000); world.connect(m.input);
            b[1] = { input: world, lp: world };                                    // World
            const sfx = G.filter('lowpass', 22000); sfx.connect(world);
            b[2] = { input: sfx, lp: sfx };                                        // Sfx
            const taHp = G.filter('highpass', 10); const taLp = G.filter('lowpass', 22000);
            taHp.connect(taLp).connect(world);
            b[3] = { input: taHp, hp: taHp, lp: taLp };                            // TrainAmbient
            const vd = G.filter('lowpass', 22000); vd.connect(m.input);
            b[4] = { input: vd, lp: vd };                                          // Void
            const ui = G.filter('lowpass', 22000); ui.connect(m.input);
            b[5] = { input: ui, lp: ui };                                          // Ui
            G.buses = b;
        },

        route: function (ch) {
            const G = IronMawWebAudioFx_G;
            const st = ch.__imfx;
            const code = st.code;
            const bus = code > 0 ? (code - 1) % 8 : 0;
            const cut = code > 0 ? Math.floor((code - 1) / 8) : 0;
            const target = (G.buses[bus] || G.buses[0]).input;

            let head = target;
            if (cut > 0 && cut < G.CUTOFFS.length) {
                if (!st.lp) st.lp = G.filter('lowpass', G.CUTOFFS[cut]);
                G.setHz(st.lp.frequency, G.CUTOFFS[cut], 0.03);
                try { st.lp.disconnect(); } catch (e) { }
                st.lp.connect(target);
                head = st.lp;
            } else if (st.lp) {
                try { st.lp.disconnect(); } catch (e) { }
            }

            try { ch.gain.disconnect(); } catch (e) { }
            ch.gain.connect(head);
        },

        patchChannel: function (ch) {
            const G = IronMawWebAudioFx_G;
            if (!ch || ch.__imfx || !ch.gain || typeof ch.configurePanningNodes !== 'function' || typeof ch.set3D !== 'function')
                return;
            ch.__imfx = { code: 0, lp: null };
            G.stats.channels++;

            const origConfigure = ch.configurePanningNodes;
            ch.configurePanningNodes = function () {
                origConfigure.apply(this, arguments);
                if (this.source) G.route(this); // Unity just reconnected gain -> destination
            };

            const origSet3D = ch.set3D;
            ch.set3D = function (level) {
                const d = G.decode(level);
                if (d.code !== this.__imfx.code) {
                    if (d.code > 0 && this.__imfx.code === 0) G.stats.tagged++;
                    this.__imfx.code = d.code;
                    G.route(this);
                }
                origSet3D.call(this, d.clean);
            };

            // Tripwire only. The sample-rate pitch bug is fixed at the root (forceUnityContextRate).
            if (typeof ch.setPitch === 'function') {
                const origPitch = ch.setPitch;
                ch.setPitch = function (p) {
                    if (p > 3 || p < 0.25) G.warnPitch(p);
                    origPitch.call(this, p);
                };
            }

            if (typeof ch.release === 'function') {
                const origRelease = ch.release;
                ch.release = function () {
                    origRelease.apply(this, arguments);
                    if (this.__imfx && this.__imfx.lp) { try { this.__imfx.lp.disconnect(); } catch (e) { } }
                };
            }

            // Already playing (created before we hooked in): move it off the destination now.
            if (ch.source) G.route(ch);
        },

        // Unity Web pitch bug (6000.7): clips are decoded at the AudioContext rate (= the output
        // device rate: 48 kHz typical, 192 kHz on some interfaces) and that rate is reported to native
        // code as the clip frequency (JS_Sound_GetMetaData). Native code then scales any SCRIPTED
        // AudioSource.pitch by an inconsistent clipRate/44100 factor — x4.35 at 192 kHz, sometimes
        // not at all, so it can't be undone downstream. Running Unity's context at 44.1 kHz makes
        // every decoded buffer 44.1 kHz, the factor exactly 1, and decoded audio 4x smaller in RAM
        // on 192 kHz machines; the browser resamples the output to the device itself.
        // Only contexts created before Unity owns WEBAudio.audioContext are affected — i.e. Unity's
        // own (JS_Sound_Init runs at engine start-up, long before Photon's); Photon's mic context must keep the device rate
        // (Firefox refuses a mic stream at a different rate) and its voice outputs pass their own.
        forceUnityContextRate: function () {
            if (typeof window === 'undefined') return;
            const Orig = window.AudioContext;
            if (!Orig || Orig.__imfxPatched) return;
            const RATE = 44100;
            const Patched = function (options) {
                // Active until Unity owns its context; anything created after that (Photon) is untouched.
                const unityHasContext = typeof WEBAudio !== 'undefined' && WEBAudio && WEBAudio.audioContext;
                if (unityHasContext) {
                    window.AudioContext = Orig;
                    return new Orig(options);
                }
                if (!options || options.sampleRate === undefined) {
                    try {
                        const ctx = new Orig(Object.assign({}, options || {}, { 'sampleRate': RATE }));
                        IronMawWebAudioFx_G.forcedRate = RATE;
                        IronMawWebAudioFx_G.lofiWrap(ctx);
                        return ctx;
                    } catch (e) {
                        console.warn('[IronMaw] Web audio: could not run Unity audio at ' + RATE + ' Hz (' + e + '), using the device rate.');
                    }
                }
                const ctx = new Orig(options);
                IronMawWebAudioFx_G.lofiWrap(ctx);
                return ctx;
            };
            Patched.prototype = Orig.prototype;
            Patched.__imfxPatched = true;
            window.AudioContext = Patched;
        },

        // Tripwire for the "5x squeaky pitch" bug seen on Web (Doppler suspected). Rate-limited.
        warnPitch: function (p) {
            const G = IronMawWebAudioFx_G;
            G.stats.pitchWarnings++;
            const now = Date.now();
            if (now - G.lastPitchWarn < 3000) return;
            G.lastPitchWarn = now;
            console.warn('[IronMaw] Web audio: suspicious channel pitch ' + p.toFixed(3) + ' (total ' + G.stats.pitchWarnings + ')');
        },

        makeImpulse: function (seconds) {
            const ctx = IronMawWebAudioFx_G.ctx;
            const len = Math.max(1, Math.floor(ctx.sampleRate * Math.min(4, Math.max(0.1, seconds * 1.2))));
            const ir = ctx.createBuffer(2, len, ctx.sampleRate);
            const k = 6.9 / Math.max(0.05, seconds) / ctx.sampleRate; // -60 dB at decay time
            for (let c = 0; c < 2; c++) {
                const d = ir.getChannelData(c);
                for (let i = 0; i < len; i++) d[i] = (Math.random() * 2 - 1) * Math.exp(-k * i);
            }
            return ir;
        },

        setReverb: function (wet, decay, tc) {
            const G = IronMawWebAudioFx_G;
            const m = G.master;
            const r = G.reverb;
            const want = wet > 0.0005;

            if (want) {
                if (r.offTimer) { clearTimeout(r.offTimer); r.offTimer = 0; }
                // A convolver burns CPU even at zero wet — only exists while the reverb is audible.
                if (!r.conv || Math.abs(decay - r.decay) > r.decay * 0.15) {
                    const conv = G.ctx.createConvolver();
                    conv.buffer = G.makeImpulse(decay);
                    m.shaper.connect(conv).connect(m.wet);
                    const old = r.conv;
                    r.conv = conv;
                    r.decay = decay;
                    if (old) setTimeout(function () { try { old.disconnect(); } catch (e) { } }, 200);
                }
                r.active = true;
                G.setGain(m.wet.gain, wet, tc);
            } else if (r.active) {
                r.active = false;
                G.setGain(m.wet.gain, 0, tc);
                r.offTimer = setTimeout(function () {
                    r.offTimer = 0;
                    if (!r.active && r.conv) { try { r.conv.disconnect(); } catch (e) { } r.conv = null; }
                }, 1000);
            }
        },

        distortionCurve: function (level) {
            if (level <= 0.001) return null; // null curve = transparent
            const k = 2 * level / Math.max(0.001, 1 - level); // FMOD-style soft clip
            const n = 2048;
            const curve = new Float32Array(n);
            for (let i = 0; i < n; i++) {
                const x = i * 2 / (n - 1) - 1;
                curve[i] = (1 + k) * x / (1 + k * Math.abs(x));
            }
            return curve;
        },
    },

    // Runs while the framework JS is evaluated — before main() and Unity's JS_Sound_Init.
    $IronMawWebAudioFx_G__deps: ['$WEBAudio'],
    $IronMawWebAudioFx_G__postset: 'IronMawWebAudioFx_G.forceUnityContextRate();',

    IronMawWebAudioFx_Init__deps: ['$IronMawWebAudioFx_G', '$WEBAudio'],
    IronMawWebAudioFx_Init: function () {
        const G = IronMawWebAudioFx_G;
        if (G.ready) return 1;
        try {
            if (typeof WEBAudio === 'undefined' || !WEBAudio) return -1;
            if (!WEBAudio.audioContext || !WEBAudio.audioInstances) return 0; // JS_Sound_Init not run yet
            G.ctx = WEBAudio.audioContext;
            G.build();

            // Catch every channel Unity creates from now on...
            const raw = WEBAudio.audioInstances;
            WEBAudio.audioInstances = new Proxy(raw, {
                set: function (target, key, value) {
                    target[key] = value;
                    if (value && typeof value === 'object') G.patchChannel(value);
                    return true;
                }
            });
            // ...and the ones that already exist (menu music starts before us).
            for (const key in raw) G.patchChannel(raw[key]);

            G.ready = true;
            window.ironMawAudioFx = { stats: function () { return Object.assign({}, G.stats); } };
            setTimeout(function () {
                console.log('[IronMaw] Web audio FX: Unity context ' + G.ctx.sampleRate + ' Hz' + (G.forcedRate ? ' (forced)' : ' (device rate — pitch bug possible!)')
                    + ', ' + G.stats.channels + ' channels hooked, ' + G.stats.tagged + ' tagged by bus.'
                    + (G.stats.tagged === 0 && G.stats.channels > 0 ? ' No tags arrived — per-bus FX inactive, master FX still on.' : '')
                    + (G.lofi.off ? ' Lo-fi OFF (?lofi=0).' : ' Lo-fi: ' + G.stats.lofiClips + ' clips in ' + Math.round(G.stats.lofiMs) + ' ms'
                        + (G.lofi.cfg ? ' (default ' + G.lofi.cfg.def + ' Hz, ' + G.lofi.cfg.ex.length + ' exceptions)' : ' (no rate table yet)')
                        + (G.stats.lofiFailed ? ', ' + G.stats.lofiFailed + ' FAILED' : '') + '.'));
            }, 15000);
            return 1;
        } catch (e) {
            console.error('[IronMaw] Web audio FX init failed: ' + e);
            return -1;
        }
    },

    // "default;seconds:rate,..." from WebAudioMixerProfileSO.LofiConfig. Works before Init (no WEBAudio needed).
    IronMawWebAudioFx_SetLofi__deps: ['$IronMawWebAudioFx_G'],
    IronMawWebAudioFx_SetLofi: function (configPtr) {
        try { IronMawWebAudioFx_G.lofiConfigure(UTF8ToString(configPtr)); }
        catch (e) { console.error('[IronMaw] Web audio lo-fi config failed: ' + e); }
    },

    IronMawWebAudioFx_SetCompressor__deps: ['$IronMawWebAudioFx_G'],
    IronMawWebAudioFx_SetCompressor: function (thresholdDb, attackMs, releaseMs, makeupDb) {
        const G = IronMawWebAudioFx_G;
        if (!G.ready) return;
        const c = G.master.comp;
        c.threshold.value = thresholdDb;
        c.attack.value = Math.max(0, attackMs / 1000);
        c.release.value = Math.max(0.001, releaseMs / 1000);
        // Web Audio's compressor adds automatic makeup gain ((1/fullRangeGain)^0.6, spec); FMOD's
        // doesn't. Undo it, then apply the mixer's own makeup.
        const fullRangeDb = thresholdDb * (1 - 1 / c.ratio.value);
        const autoMakeupDb = -0.6 * fullRangeDb;
        G.master.makeup.gain.value = Math.pow(10, (makeupDb - autoMakeupDb) / 20);
    },

    IronMawWebAudioFx_SetMaster__deps: ['$IronMawWebAudioFx_G'],
    IronMawWebAudioFx_SetMaster: function (lowpassHz, distortion, dryMb, roomMb, lateMb, decaySeconds, tc) {
        const G = IronMawWebAudioFx_G;
        if (!G.ready) return;
        const m = G.master;
        G.setHz(m.lowpass.frequency, lowpassHz, tc);

        const level = Math.round(distortion * 200) / 200; // regenerate the curve only on real changes
        if (m.shaperLevel !== level) {
            m.shaperLevel = level;
            m.shaper.curve = G.distortionCurve(level);
        }

        G.setGain(m.dry.gain, G.mbToGain(dryMb), tc);
        G.setReverb(G.mbToGain(roomMb + lateMb), decaySeconds, tc);
    },

    IronMawWebAudioFx_SetBuses__deps: ['$IronMawWebAudioFx_G'],
    IronMawWebAudioFx_SetBuses: function (worldLp, sfxLp, trainHp, trainLp, voidLp, uiLp, tc) {
        const G = IronMawWebAudioFx_G;
        if (!G.ready) return;
        const b = G.buses;
        G.setHz(b[1].lp.frequency, worldLp, tc);
        G.setHz(b[2].lp.frequency, sfxLp, tc);
        G.setHz(b[3].hp.frequency, trainHp, tc);
        G.setHz(b[3].lp.frequency, trainLp, tc);
        G.setHz(b[4].lp.frequency, voidLp, tc);
        G.setHz(b[5].lp.frequency, uiLp, tc);
    },
});
