// IRON MAW — web output for remote Photon Voice streams (see IronMawWebVoiceOut.cs).
//
// Same ring-buffer mechanics as Photon's WebAudioAudioOut.jslib (looping position buffer feeds the
// worklet so the read head is locked to the audio clock; C# writes frames at offsets it computes from
// GetOutPos), but with a richer node graph:
//
//   worklet -+- bypass ------------+
//            +- megaphone (mix) ---+-> highpass -> lowpass -+- dry ---------------+
//                                   +- convolver(short) --+-> volume -+- panner -> spatial -> destination
//                                   +- convolver(long) ---+           +- flat ---------------> destination
//
// Option-object keys are quoted so a Closure pass can't rename them.
// Every speaker owns its AudioContext (created at the stream's sample rate, as Photon does), so a
// context per remote voice: fine for a 4-player co-op.
mergeInto(LibraryManager.library, {

    $IronMawVoiceOut_G: {
        sources: null,
        workletUrl: null,
        gestureHooked: false,

        init: function () {
            if (IronMawVoiceOut_G.sources) return;
            IronMawVoiceOut_G.sources = new Map();

            const workletSrc = `
                class IronMawVoicePlayProcessor extends AudioWorkletProcessor {
                    constructor(options) {
                        super(options);
                        this.channels = options.processorOptions.channels;
                        this.bufferLen = options.processorOptions.bufferSamples;
                        this.buffers = [];
                        for (let ch = 0; ch < this.channels; ch++)
                            this.buffers.push(new Float32Array(this.bufferLen));

                        // [interleaved samples, write offset in frames]
                        this.port.onmessage = (e) => {
                            const data = e.data[0];
                            let dst = e.data[1];
                            const channels = this.channels;
                            const bufferLen = this.bufferLen;
                            const frames = data.length / channels;
                            for (let i = 0; i < frames; i++) {
                                for (let ch = 0; ch < channels; ch++)
                                    this.buffers[ch][dst] = data[i * channels + ch];
                                dst++;
                                if (dst >= bufferLen) dst = 0;
                            }
                        };
                    }

                    process(inputs, outputs) {
                        if (inputs[0].length == 0) return true; // during init / disposal
                        const bufPos = inputs[0][0][0] | 0;     // position buffer (see Start)
                        const out = outputs[0];
                        const outLen = out[0].length;
                        const bufferLen = this.bufferLen;
                        const len1 = Math.min(outLen, bufferLen - bufPos);

                        for (let ch = 0; ch < out.length; ch++) {
                            const b = this.buffers[Math.min(ch, this.channels - 1)];
                            out[ch].set(b.subarray(bufPos, bufPos + len1), 0);
                            if (len1 < outLen) out[ch].set(b.subarray(0, outLen - len1), len1);
                        }

                        const next = bufPos + outLen;
                        this.port.postMessage(next >= bufferLen ? next - bufferLen : next);
                        return true;
                    }
                }
                registerProcessor('ironmaw-voice-play-processor', IronMawVoicePlayProcessor);
            `;
            IronMawVoiceOut_G.workletUrl = URL.createObjectURL(new Blob([workletSrc], { 'type': 'text/javascript' }));
        },

        // Contexts created before a user gesture start suspended (autoplay policy). By the time a
        // remote voice arrives the player has clicked through menus, but a resume on the next
        // gesture is cheap insurance (Safari also suspends on interruptions).
        hookGestureResume: function () {
            if (IronMawVoiceOut_G.gestureHooked) return;
            IronMawVoiceOut_G.gestureHooked = true;
            const resumeAll = function () {
                for (const s of IronMawVoiceOut_G.sources.values()) {
                    const st = s.ctx.state;
                    if (st === 'suspended' || st === 'interrupted') s.ctx.resume();
                }
            };
            window.addEventListener('pointerdown', resumeAll, true);
            window.addEventListener('keydown', resumeAll, true);
            window.addEventListener('touchstart', resumeAll, true);
        },

        // Exponentially decaying stereo noise: a cheap procedural room. No asset to ship.
        makeImpulse: function (ctx, seconds, decay, preDelay) {
            const rate = ctx.sampleRate;
            const len = Math.max(1, Math.floor(rate * seconds));
            const pre = Math.floor(rate * preDelay);
            const ir = ctx.createBuffer(2, len, rate);
            for (let ch = 0; ch < 2; ch++) {
                const d = ir.getChannelData(ch);
                for (let i = pre; i < len; i++)
                    d[i] = (Math.random() * 2 - 1) * Math.pow(1 - i / len, decay);
            }
            return ir;
        },

        // Megaphone chain (recipe and C# twin: MegaphoneVoice.cs / MegaphoneVoiceFilter.cs):
        //   in -> hp -> hp -> honk -> ring -> shaper(+hiss) -> lp -> lp -+- direct -----+-> outGain -> travel
        //                                                                 +- comb delay -+
        //   travel -+-------------------------------------------+-> mix -> (route highpass/air lowpass)
        //           +- echo1 delay -> g1 -+-> echoLp ------------+
        //           +- echo2 delay -> g2 -+
        // No feedback loops: Web Audio forces >= 128 frames of delay into any cycle, too long for a horn comb.
        buildMegaphone: function (ctx) {
            const biquad = function (type) {
                const f = ctx.createBiquadFilter();
                f.type = type;
                return f;
            };
            const m = {};
            // Input gate: closed while off, so the travel/echo delays hold silence, not words already heard dry.
            m.input = ctx.createGain();
            m.input.gain.value = 0;
            m.hp1 = biquad('highpass'); m.hp2 = biquad('highpass');
            m.honk = biquad('peaking'); m.ring = biquad('peaking');
            m.shaper = ctx.createWaveShaper();
            m.shaper['oversample'] = '2x'; // the drive aliases badly at 48 kHz without it
            m.lp1 = biquad('lowpass'); m.lp2 = biquad('lowpass');
            m.postHp = biquad('highpass'); // asymmetric clipping rectifies: kill the envelope thump below the band
            m.comb = ctx.createDelay(0.01);
            m.combGain = ctx.createGain();
            m.out = ctx.createGain();
            m.travel = ctx.createDelay(2.0);
            m.echo1 = ctx.createDelay(3.0);
            m.echo2 = ctx.createDelay(3.0);
            m.echo1Gain = ctx.createGain(); m.echo2Gain = ctx.createGain();
            m.echoLp = biquad('lowpass');
            m.output = ctx.createGain();
            m.output.gain.value = 0;
            m.echo1Gain.gain.value = 0; m.echo2Gain.gain.value = 0;

            // Amp hiss: 2 s of looping white noise into the shaper's output (heard only while the mix is up).
            const rate = ctx.sampleRate;
            const noiseBuf = ctx.createBuffer(1, rate * 2, rate);
            const nd = noiseBuf.getChannelData(0);
            for (let i = 0; i < nd.length; i++) nd[i] = Math.random() * 2 - 1;
            m.noise = ctx.createBufferSource();
            m.noise.buffer = noiseBuf;
            m.noise.loop = true;
            m.hiss = ctx.createGain();
            m.hiss.gain.value = 0;

            m.input.connect(m.hp1).connect(m.hp2).connect(m.honk).connect(m.ring).connect(m.shaper).connect(m.postHp).connect(m.lp1);
            m.noise.connect(m.hiss).connect(m.postHp);
            m.lp1.connect(m.lp2);
            m.lp2.connect(m.out);
            m.lp2.connect(m.comb).connect(m.combGain).connect(m.out);
            m.out.connect(m.travel);
            m.travel.connect(m.output);
            m.travel.connect(m.echo1).connect(m.echo1Gain).connect(m.echoLp);
            m.travel.connect(m.echo2).connect(m.echo2Gain).connect(m.echoLp);
            m.echoLp.connect(m.output);
            m.noise.start();
            return m;
        },

        setParam: function (ctx, param, value, timeConstant) {
            if (timeConstant > 0) param.setTargetAtTime(value, ctx.currentTime, timeConstant);
            else param.setValueAtTime(value, ctx.currentTime);
        },

        setPos3: function (node, x, y, z) {
            if (node.positionX) {
                const t = node.context ? node.context.currentTime : 0;
                node.positionX.setValueAtTime(x, t);
                node.positionY.setValueAtTime(y, t);
                node.positionZ.setValueAtTime(z, t);
            } else {
                node.setPosition(x, y, z);
            }
        },
    },

    IronMawVoiceOut_Start__deps: ['$IronMawVoiceOut_G'],
    IronMawVoiceOut_Start: function (handle, sampleRate, channels, bufferSamples) {
        IronMawVoiceOut_G.init();
        IronMawVoiceOut_G.hookGestureResume();

        const ctx = new AudioContext({ 'sampleRate': sampleRate });
        const s = { ctx: ctx, playPos: 0, ready: false };
        IronMawVoiceOut_G.sources.set(handle, s);

        ctx.audioWorklet.addModule(IronMawVoiceOut_G.workletUrl).then(function () {
            if (IronMawVoiceOut_G.sources.get(handle) !== s) return; // stopped meanwhile

            const proc = new AudioWorkletNode(ctx, 'ironmaw-voice-play-processor', {
                'outputChannelCount': [channels],
                'processorOptions': { 'channels': channels, 'bufferSamples': bufferSamples }
            });
            proc.port.onmessage = function (e) { s.playPos = e.data; };

            const highpass = ctx.createBiquadFilter();
            highpass.type = 'highpass';
            highpass.frequency.value = 120;
            highpass.Q.value = 0.7071;

            const lowpass = ctx.createBiquadFilter();
            lowpass.type = 'lowpass';
            lowpass.frequency.value = 20000;
            lowpass.Q.value = 0.7071;

            const dry = ctx.createGain();
            const wetShort = ctx.createGain();
            const wetLong = ctx.createGain();
            wetShort.gain.value = 0;
            wetLong.gain.value = 0;

            const convShort = ctx.createConvolver();
            convShort.buffer = IronMawVoiceOut_G.makeImpulse(ctx, 0.45, 3.0, 0.004);
            const convLong = ctx.createConvolver();
            convLong.buffer = IronMawVoiceOut_G.makeImpulse(ctx, 2.2, 2.2, 0.02);

            const volume = ctx.createGain();

            const panner = new PannerNode(ctx, {
                'panningModel': 'equalpower',
                'distanceModel': 'linear',
                'refDistance': 7,
                'maxDistance': 50,
                'rolloffFactor': 1
            });
            const spatial = ctx.createGain();
            const flat = ctx.createGain();
            spatial.gain.value = 0;
            flat.gain.value = 1;

            // Megaphone insert (VoiceRoute.Loudspeaker), crossfaded against a straight bypass. Its static tone
            // arrives through IronMawVoiceOut_ConfigureMegaphone; until then the mix stays 0.
            const bypass = ctx.createGain();
            const mega = IronMawVoiceOut_G.buildMegaphone(ctx);
            proc.connect(bypass).connect(highpass);
            proc.connect(mega.input);
            mega.output.connect(highpass);

            highpass.connect(lowpass);
            lowpass.connect(dry).connect(volume);
            lowpass.connect(convShort).connect(wetShort).connect(volume);
            lowpass.connect(convLong).connect(wetLong).connect(volume);
            volume.connect(panner).connect(spatial).connect(ctx.destination);
            volume.connect(flat).connect(ctx.destination);

            // Looping buffer whose channel 0 holds its own sample indices: the worklet reads the
            // current ring position from its input, locked to the audio clock.
            const posBuf = ctx.createBuffer(channels, bufferSamples, ctx.sampleRate);
            const pos = posBuf.getChannelData(0);
            for (let i = 0; i < pos.length; i++) pos[i] = i;
            const source = ctx.createBufferSource();
            source.buffer = posBuf;
            source.loop = true;
            source.connect(proc);
            source.start();

            s.proc = proc;
            s.highpass = highpass;
            s.lowpass = lowpass;
            s.wetShort = wetShort;
            s.wetLong = wetLong;
            s.volume = volume;
            s.panner = panner;
            s.spatial = spatial;
            s.flat = flat;
            s.source = source;
            s.bypass = bypass;
            s.mega = mega;
            s.ready = true;

            // Settings that arrived before the worklet loaded.
            if (s.pending) {
                for (const fn of s.pending) fn();
                s.pending = null;
            }
            ctx.resume();
        }, function (err) {
            console.error('[IronMaw] voice out: audioWorklet.addModule failed', err);
        });

        return 0;
    },

    IronMawVoiceOut_GetOutPos__deps: ['$IronMawVoiceOut_G'],
    IronMawVoiceOut_GetOutPos: function (handle) {
        const s = IronMawVoiceOut_G.sources && IronMawVoiceOut_G.sources.get(handle);
        return s ? s.playPos : 0;
    },

    IronMawVoiceOut_Write__deps: ['$IronMawVoiceOut_G'],
    IronMawVoiceOut_Write: function (handle, data, dataLength, offsetSamples) {
        const s = IronMawVoiceOut_G.sources && IronMawVoiceOut_G.sources.get(handle);
        if (!s || !s.ready) return;
        const x = HEAPF32.slice(data >> 2, (data >> 2) + dataLength);
        s.proc.port.postMessage([x, offsetSamples]);
    },

    IronMawVoiceOut_Stop__deps: ['$IronMawVoiceOut_G'],
    IronMawVoiceOut_Stop: function (handle) {
        const s = IronMawVoiceOut_G.sources && IronMawVoiceOut_G.sources.get(handle);
        if (!s) return;
        IronMawVoiceOut_G.sources.delete(handle);
        s.ctx.close();
    },

    // Applied now if the graph exists, otherwise queued until the worklet finishes loading.
    $IronMawVoiceOut_Apply__deps: ['$IronMawVoiceOut_G'],
    $IronMawVoiceOut_Apply: function (handle, key, fn) {
        const s = IronMawVoiceOut_G.sources && IronMawVoiceOut_G.sources.get(handle);
        if (!s) return;
        if (s.ready) { fn(s); return; }
        if (!s.pendingMap) s.pendingMap = {};
        s.pendingMap[key] = function () { fn(s); };
        s.pending = Object.values(s.pendingMap);
    },

    IronMawVoiceOut_SetVolume__deps: ['$IronMawVoiceOut_Apply'],
    IronMawVoiceOut_SetVolume: function (handle, gain) {
        IronMawVoiceOut_Apply(handle, 'volume', function (s) {
            // A short ramp instead of a step: plain .value assignment clicks.
            IronMawVoiceOut_G.setParam(s.ctx, s.volume.gain, gain, 0.02);
        });
    },

    IronMawVoiceOut_SetSpatial__deps: ['$IronMawVoiceOut_Apply'],
    IronMawVoiceOut_SetSpatial: function (handle, blend, refDistance, maxDistance, rolloff) {
        IronMawVoiceOut_Apply(handle, 'spatial', function (s) {
            IronMawVoiceOut_G.setParam(s.ctx, s.spatial.gain, blend, 0.05);
            IronMawVoiceOut_G.setParam(s.ctx, s.flat.gain, 1 - blend, 0.05);
            s.panner.refDistance = refDistance;
            s.panner.maxDistance = Math.max(refDistance + 0.01, maxDistance);
            s.panner.rolloffFactor = rolloff; // 0 = direction only (the loudspeaker computes its own distance gain)
        });
    },

    // Static megaphone tone. The drive curve comes from C# (MegaphoneVoiceSettings.BuildDriveCurve), so both
    // engines clip identically.
    IronMawVoiceOut_ConfigureMegaphone__deps: ['$IronMawVoiceOut_Apply'],
    IronMawVoiceOut_ConfigureMegaphone: function (handle, bandLowHz, bandHighHz, honkHz, honkDb, honkQ, ringHz, ringDb, ringQ,
                                                  curvePtr, curveLength, hiss, combSeconds, combGain, outputGain,
                                                  echoTap1, echoTap2, echoLowpassHz) {
        const curve = HEAPF32.slice(curvePtr >> 2, (curvePtr >> 2) + curveLength);
        IronMawVoiceOut_Apply(handle, 'megaConfig', function (s) {
            const m = s.mega;
            const t = s.ctx.currentTime;
            const nyquist = s.ctx.sampleRate / 2 - 1;
            const set = function (param, v) { param.setValueAtTime(v, t); };
            set(m.hp1.frequency, bandLowHz); set(m.hp1.Q, 0.7071);
            set(m.hp2.frequency, bandLowHz); set(m.hp2.Q, 0.7071);
            set(m.postHp.frequency, bandLowHz); set(m.postHp.Q, 0.7071);
            set(m.lp1.frequency, Math.min(bandHighHz, nyquist)); set(m.lp1.Q, 0.7071);
            set(m.lp2.frequency, Math.min(bandHighHz, nyquist)); set(m.lp2.Q, 0.7071);
            set(m.honk.frequency, honkHz); set(m.honk.gain, honkDb); set(m.honk.Q, honkQ);
            set(m.ring.frequency, Math.min(ringHz, nyquist)); set(m.ring.gain, ringDb); set(m.ring.Q, ringQ);
            m.shaper['curve'] = curve;
            set(m.hiss.gain, hiss);
            set(m.comb.delayTime, combSeconds);
            set(m.combGain.gain, combGain);
            set(m.out.gain, outputGain);
            set(m.echoLp.frequency, Math.min(echoLowpassHz, nyquist));
            s.megaTaps = [echoTap1, echoTap2];
        });
    },

    // Per-frame megaphone state: mix (crossfade with the bypass), travel delay and echo levels. On entry (mix was 0)
    // the delays jump to the current distance instead of gliding up from zero.
    IronMawVoiceOut_SetMegaphone__deps: ['$IronMawVoiceOut_Apply'],
    IronMawVoiceOut_SetMegaphone: function (handle, mix, delaySeconds, echo1, echo2) {
        IronMawVoiceOut_Apply(handle, 'mega', function (s) {
            const m = s.mega;
            const ctx = s.ctx;
            const taps = s.megaTaps || [0.26, 0.57];
            const entering = mix > 0 && !s.megaOn;
            s.megaOn = mix > 0;
            // Delay changes glide (tau 0.25 s): a step would click, the glide reads as a little Doppler.
            const tc = entering ? 0 : 0.25;
            IronMawVoiceOut_G.setParam(ctx, m.travel.delayTime, delaySeconds, tc);
            IronMawVoiceOut_G.setParam(ctx, m.echo1.delayTime, taps[0], 0);
            IronMawVoiceOut_G.setParam(ctx, m.echo2.delayTime, taps[1], 0);
            IronMawVoiceOut_G.setParam(ctx, m.echo1Gain.gain, echo1, 0.06);
            IronMawVoiceOut_G.setParam(ctx, m.echo2Gain.gain, echo2, 0.06);
            IronMawVoiceOut_G.setParam(ctx, m.output.gain, mix, 0.03);
            IronMawVoiceOut_G.setParam(ctx, s.bypass.gain, 1 - mix, 0.03);
            IronMawVoiceOut_G.setParam(ctx, m.input.gain, mix > 0 ? 1 : 0, entering ? 0 : 0.03);
        });
    },

    IronMawVoiceOut_SetPose__deps: ['$IronMawVoiceOut_Apply'],
    IronMawVoiceOut_SetPose: function (handle, px, py, pz, lx, ly, lz, fx, fy, fz, ux, uy, uz) {
        IronMawVoiceOut_Apply(handle, 'pose', function (s) {
            IronMawVoiceOut_G.setPos3(s.panner, px, py, pz);
            const l = s.ctx.listener;
            if (l.positionX) {
                const t = s.ctx.currentTime;
                l.positionX.setValueAtTime(lx, t); l.positionY.setValueAtTime(ly, t); l.positionZ.setValueAtTime(lz, t);
                l.forwardX.setValueAtTime(fx, t); l.forwardY.setValueAtTime(fy, t); l.forwardZ.setValueAtTime(fz, t);
                l.upX.setValueAtTime(ux, t); l.upY.setValueAtTime(uy, t); l.upZ.setValueAtTime(uz, t);
            } else {
                l.setPosition(lx, ly, lz);
                l.setOrientation(fx, fy, fz, ux, uy, uz);
            }
        });
    },

    IronMawVoiceOut_SetFilters__deps: ['$IronMawVoiceOut_Apply'],
    IronMawVoiceOut_SetFilters: function (handle, highpassHz, lowpassHz, timeConstant) {
        IronMawVoiceOut_Apply(handle, 'filters', function (s) {
            const nyquist = s.ctx.sampleRate / 2;
            IronMawVoiceOut_G.setParam(s.ctx, s.highpass.frequency, Math.min(highpassHz, nyquist), timeConstant);
            IronMawVoiceOut_G.setParam(s.ctx, s.lowpass.frequency, Math.min(lowpassHz, nyquist), timeConstant);
        });
    },

    IronMawVoiceOut_SetReverb__deps: ['$IronMawVoiceOut_Apply'],
    IronMawVoiceOut_SetReverb: function (handle, wetShort, wetLong, timeConstant) {
        IronMawVoiceOut_Apply(handle, 'reverb', function (s) {
            IronMawVoiceOut_G.setParam(s.ctx, s.wetShort.gain, wetShort, timeConstant);
            IronMawVoiceOut_G.setParam(s.ctx, s.wetLong.gain, wetLong, timeConstant);
        });
    },
});
