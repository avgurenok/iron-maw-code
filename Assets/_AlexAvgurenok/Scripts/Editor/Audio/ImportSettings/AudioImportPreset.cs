using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;

namespace Avgurenok.Editor
{
    /// <summary>
    /// A partial set of AudioImporter settings: only fields whose "set" flag is on are written, the rest stay as they are.
    /// Sample settings go to the default settings or to one platform override; mono/normalize/background/ambisonic are
    /// importer-wide.
    /// Web (the "WebGL" override) is special: Unity always encodes AAC at 44.1 kHz there and rejects any other format or
    /// rate (SetOverrideSampleSettings returns false), so those two are forced; Quality picks the AAC bitrate in steps
    /// (measured 2026-12-09: q&lt;=25 96 kbps, &lt;=50 128, &lt;=75 160, else 192). Without a Web override, Web builds
    /// use the Default settings with the same AAC coercion.
    /// </summary>
    [Serializable, NoAutoStaticsCleanup]
    public sealed class AudioImportPreset
    {
        public const string Web = "WebGL";
        public static readonly string[] Platforms = { "", "Standalone", Web };
        public static readonly uint[] SampleRates = { 8000, 11025, 22050, 44100, 48000 };

        [Tooltip("Preset name in AudioImportPresetStore; empty for an unsaved preset.")]
        public string name = "";
        [Tooltip("Empty = default settings, else a platform override (Standalone = desktop, WebGL = Web).")]
        public string platform = "";
        [Tooltip("Remove the platform override instead of writing it.")]
        public bool clearOverride;

        public bool setLoadType;
        public AudioClipLoadType loadType = AudioClipLoadType.DecompressOnLoad;
        public bool setFormat;
        public AudioCompressionFormat format = AudioCompressionFormat.Vorbis;
        public bool setQuality;
        [Range(1, 100)] public int quality = 25;
        public bool setSampleRate;
        public AudioSampleRateSetting sampleRateSetting = AudioSampleRateSetting.OverrideSampleRate;
        public uint sampleRate = 22050;
        public bool setPreload;
        public bool preload;
        public bool setMono;
        public bool mono;
        public bool setNormalize;
        public bool normalize = true;
        public bool setBackground;
        public bool loadInBackground;
        public bool setAmbisonic;
        public bool ambisonic;
        [Tooltip("Web target only: per clip, copy Load Type and Preload from the clip's desktop settings " +
                 "(Standalone override, else Default). Overrides the Load Type/Preload fields.")]
        public bool followDesktop;

        public bool IsDefaultTarget => string.IsNullOrEmpty(platform);
        public bool IsWeb => platform == Web;

        public bool HasAnyChange => clearOverride && !IsDefaultTarget || setLoadType || setFormat || setQuality || setSampleRate
                                    || setPreload || setMono || setNormalize || setBackground || setAmbisonic
                                    || IsWeb && followDesktop;

        /// <summary>What a desktop player uses: the Standalone override if there is one, else Default.</summary>
        public static AudioImporterSampleSettings DesktopSettings(AudioImporter imp) =>
            imp.ContainsSampleSettingsOverride("Standalone") ? imp.GetOverrideSampleSettings("Standalone") : imp.defaultSampleSettings;

        /// <summary>AAC bitrate the Web build gets for an importer quality (0..1), from measured steps.</summary>
        public static int WebKbps(float quality) => quality <= 0.25f ? 96 : quality <= 0.5f ? 128 : quality <= 0.75f ? 160 : 192;

        public AudioImportPreset Clone() => (AudioImportPreset)MemberwiseClone();

        /// <summary>Seed for AudioImportPresetStore when its file is missing; edit presets in the window, not here.</summary>
        public static readonly (string name, Func<AudioImportPreset> make)[] BuiltIn =
        {
            ("sfx-mono", () => Sfx(true)),
            ("sfx-stereo", () => Sfx(false)),
            ("music-stream", () => new AudioImportPreset
            {
                setLoadType = true, loadType = AudioClipLoadType.Streaming,
                setFormat = true, format = AudioCompressionFormat.Vorbis,
                setQuality = true, quality = 1,
                setSampleRate = true, sampleRateSetting = AudioSampleRateSetting.OverrideSampleRate, sampleRate = 11025,
                setPreload = true, preload = false,
                setMono = true, mono = false,
                setBackground = true, loadInBackground = true,
            }),
        };

        private static AudioImportPreset Sfx(bool mono) => new()
        {
            setLoadType = true, loadType = AudioClipLoadType.DecompressOnLoad,
            setFormat = true, format = AudioCompressionFormat.Vorbis,
            setQuality = true, quality = 25,
            setSampleRate = true, sampleRateSetting = AudioSampleRateSetting.OverrideSampleRate, sampleRate = 22050,
            setMono = true, mono = mono,
            setNormalize = true, normalize = true,
        };

        /// <summary>Fills every field from one importer's current settings (all "set" flags on).</summary>
        public void CaptureFrom(AudioImporter imp)
        {
            var s = !IsDefaultTarget && imp.ContainsSampleSettingsOverride(platform)
                ? imp.GetOverrideSampleSettings(platform)
                : imp.defaultSampleSettings;
            setLoadType = setFormat = setQuality = setSampleRate = setPreload = true;
            setMono = setNormalize = setBackground = setAmbisonic = true;
            loadType = s.loadType;
            format = s.compressionFormat;
            quality = Mathf.Clamp(Mathf.RoundToInt(s.quality * 100f), 1, 100);
            sampleRateSetting = s.sampleRateSetting;
            sampleRate = s.sampleRateOverride;
            preload = s.preloadAudioData;
            mono = imp.forceToMono;
            normalize = ReadNormalize(imp);
            loadInBackground = imp.loadInBackground;
            ambisonic = imp.ambisonic;
        }

        /// <summary>
        /// Writes the enabled fields into the importer (write = false only computes the diff). Returns true if anything
        /// differs. The caller saves and reimports.
        /// </summary>
        public bool ApplyTo(AudioImporter imp, List<string> diff, bool write)
        {
            int start = diff.Count;
            if (!IsDefaultTarget && clearOverride)
            {
                if (imp.ContainsSampleSettingsOverride(platform))
                {
                    diff.Add($"clear {platform} override");
                    if (write) imp.ClearSampleSettingOverride(platform);
                }
            }
            else
            {
                ApplySampleSettings(imp, diff, write);
            }

            ApplyFlag("mono", setMono, mono, imp.forceToMono, v => imp.forceToMono = v, diff, write);
            ApplyFlag("background", setBackground, loadInBackground, imp.loadInBackground, v => imp.loadInBackground = v, diff, write);
            ApplyFlag("ambisonic", setAmbisonic, ambisonic, imp.ambisonic, v => imp.ambisonic = v, diff, write);
            if (setNormalize && ReadNormalize(imp) != normalize)
            {
                diff.Add($"normalize {B(!normalize)}->{B(normalize)}");
                if (write) WriteNormalize(imp, normalize);
            }
            return diff.Count > start;
        }

        private void ApplySampleSettings(AudioImporter imp, List<string> diff, bool write)
        {
            bool newOverride = !IsDefaultTarget && !imp.ContainsSampleSettingsOverride(platform);
            // A new Web override starts from what desktop uses, so ticking it changes nothing but the codec.
            var s = IsDefaultTarget ? imp.defaultSampleSettings
                : newOverride ? (IsWeb ? DesktopSettings(imp) : imp.defaultSampleSettings)
                : imp.GetOverrideSampleSettings(platform);
            string tag = IsDefaultTarget ? "" : (IsWeb ? "Web" : platform) + " ";
            int start = diff.Count;
            if (newOverride) diff.Add($"add {(IsWeb ? "Web" : platform)} override");

            if (IsWeb)
            {
                // The only values Unity accepts on Web; anything else makes SetOverrideSampleSettings fail silently.
                s.compressionFormat = AudioCompressionFormat.AAC;
                s.sampleRateSetting = AudioSampleRateSetting.OverrideSampleRate;
                s.sampleRateOverride = 44100;
                if (followDesktop)
                {
                    var d = DesktopSettings(imp);
                    if (s.loadType != d.loadType) { diff.Add($"{tag}load {s.loadType}->{d.loadType} (desktop)"); s.loadType = d.loadType; }
                    if (s.preloadAudioData != d.preloadAudioData) { diff.Add($"{tag}preload {B(s.preloadAudioData)}->{B(d.preloadAudioData)} (desktop)"); s.preloadAudioData = d.preloadAudioData; }
                }
            }

            bool fromDesktop = IsWeb && followDesktop;
            if (setLoadType && !fromDesktop && s.loadType != loadType)
            {
                diff.Add($"{tag}load {s.loadType}->{loadType}");
                s.loadType = loadType;
            }
            if (setFormat && !IsWeb && s.compressionFormat != format)
            {
                diff.Add($"{tag}format {s.compressionFormat}->{format}");
                s.compressionFormat = format;
            }
            int q = Mathf.Clamp(quality, 1, 100);
            if (setQuality && Mathf.RoundToInt(s.quality * 100f) != q)
            {
                diff.Add($"{tag}quality {Mathf.RoundToInt(s.quality * 100f)}->{q}");
                s.quality = q / 100f;
            }
            if (setSampleRate && !IsWeb)
            {
                bool rateMatters = sampleRateSetting == AudioSampleRateSetting.OverrideSampleRate;
                if (s.sampleRateSetting != sampleRateSetting || rateMatters && s.sampleRateOverride != sampleRate)
                {
                    diff.Add($"{tag}rate {RateText(s.sampleRateSetting, s.sampleRateOverride)}->{RateText(sampleRateSetting, sampleRate)}");
                    s.sampleRateSetting = sampleRateSetting;
                    if (rateMatters) s.sampleRateOverride = sampleRate;
                }
            }
            if (setPreload && !fromDesktop && s.preloadAudioData != preload)
            {
                diff.Add($"{tag}preload {B(s.preloadAudioData)}->{B(preload)}");
                s.preloadAudioData = preload;
            }

            if (!write || diff.Count == start) return;
            if (IsDefaultTarget) imp.defaultSampleSettings = s;
            else if (!imp.SetOverrideSampleSettings(platform, s))
                throw new ArgumentException($"Unity rejected the {platform} override ({s.compressionFormat}, {RateText(s.sampleRateSetting, s.sampleRateOverride)})");
        }

        private static void ApplyFlag(string name, bool enabled, bool want, bool have, Action<bool> set, List<string> diff, bool write)
        {
            if (!enabled || want == have) return;
            diff.Add($"{name} {B(have)}->{B(want)}");
            if (write) set(want);
        }

        public static bool ReadNormalize(AudioImporter imp) =>
            new SerializedObject(imp).FindProperty("m_Normalize")?.boolValue ?? true;

        private static void WriteNormalize(AudioImporter imp, bool value)
        {
            var so = new SerializedObject(imp);
            var p = so.FindProperty("m_Normalize");
            if (p == null) throw new InvalidOperationException("AudioImporter.m_Normalize not found (Unity changed the importer layout)");
            p.boolValue = value;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        public static string RateText(AudioSampleRateSetting setting, uint rate) => setting switch
        {
            AudioSampleRateSetting.PreserveSampleRate => "preserve",
            AudioSampleRateSetting.OptimizeSampleRate => "optimize",
            _ => rate.ToString(CultureInfo.InvariantCulture),
        };

        private static string B(bool v) => v ? "1" : "0";

        /// <summary>One-line summary of the enabled fields, e.g. "Vorbis q25 22050 mono1".</summary>
        public string Summary()
        {
            var parts = new List<string>();
            string label = IsWeb ? "Web" : platform;
            if (!IsDefaultTarget) parts.Add(clearOverride ? $"[clear {label}]" : $"[{label}]");
            if (!clearOverride || IsDefaultTarget)
            {
                bool fromDesktop = IsWeb && followDesktop;
                if (fromDesktop) parts.Add("load+preload=desktop");
                if (setLoadType && !fromDesktop) parts.Add(loadType.ToString());
                if (IsWeb) parts.Add("AAC");
                else if (setFormat) parts.Add(format.ToString());
                if (setQuality) parts.Add(IsWeb ? $"q{quality} (~{WebKbps(quality / 100f)} kbps)" : $"q{quality}");
                if (setSampleRate && !IsWeb) parts.Add(RateText(sampleRateSetting, sampleRate));
                if (setPreload && !fromDesktop) parts.Add($"preload{B(preload)}");
            }
            if (setMono) parts.Add($"mono{B(mono)}");
            if (setNormalize) parts.Add($"norm{B(normalize)}");
            if (setBackground) parts.Add($"bg{B(loadInBackground)}");
            if (setAmbisonic) parts.Add($"ambi{B(ambisonic)}");
            return parts.Count == 0 ? "(nothing)" : string.Join(" ", parts);
        }

        /// <summary>
        /// Parses one "key=value" token. Keys: preset, platform, clear, load, format, quality, rate, preload, mono,
        /// normalize, background, ambisonic, fromdesktop. Returns an error text or null.
        /// </summary>
        public string Parse(string key, string value)
        {
            string v = value.Trim().ToLowerInvariant();
            switch (key.Trim().ToLowerInvariant())
            {
                case "preset":
                    var stored = AudioImportPresetStore.Find(value);
                    if (stored == null)
                        return $"unknown preset '{value}' ({string.Join(", ", AudioImportPresetStore.All().Select(p => p.name))})";
                    CopyChangesFrom(stored);
                    return null;
                case "platform":
                    return ParsePlatform(v, allowDefault: true);
                case "clear":
                    clearOverride = true;
                    return ParsePlatform(v, allowDefault: false);
                case "load":
                    setLoadType = true;
                    switch (v)
                    {
                        case "decompress": loadType = AudioClipLoadType.DecompressOnLoad; return null;
                        case "compressed": loadType = AudioClipLoadType.CompressedInMemory; return null;
                        case "streaming": case "stream": loadType = AudioClipLoadType.Streaming; return null;
                        default: return $"load: '{value}' (decompress, compressed, streaming)";
                    }
                case "format":
                    setFormat = true;
                    return Enum.TryParse(value.Trim(), true, out format) ? null : $"format: '{value}' (pcm, vorbis, adpcm, aac, mp3)";
                case "quality":
                    setQuality = true;
                    return int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out quality) && quality is >= 1 and <= 100
                        ? null : $"quality: '{value}' (1..100)";
                case "rate":
                    setSampleRate = true;
                    if (v == "preserve") { sampleRateSetting = AudioSampleRateSetting.PreserveSampleRate; return null; }
                    if (v == "optimize") { sampleRateSetting = AudioSampleRateSetting.OptimizeSampleRate; return null; }
                    sampleRateSetting = AudioSampleRateSetting.OverrideSampleRate;
                    return uint.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out sampleRate) && Array.IndexOf(SampleRates, sampleRate) >= 0
                        ? null : $"rate: '{value}' (preserve, optimize, {string.Join(", ", SampleRates)})";
                case "preload": return ParseBool(value, out preload, ref setPreload, "preload");
                case "mono": return ParseBool(value, out mono, ref setMono, "mono");
                case "normalize": return ParseBool(value, out normalize, ref setNormalize, "normalize");
                case "background": return ParseBool(value, out loadInBackground, ref setBackground, "background");
                case "ambisonic": return ParseBool(value, out ambisonic, ref setAmbisonic, "ambisonic");
                case "fromdesktop":
                {
                    bool unused = false;
                    return ParseBool(value, out followDesktop, ref unused, "fromdesktop");
                }
                default: return $"unknown key '{key}'";
            }
        }

        private string ParsePlatform(string v, bool allowDefault)
        {
            switch (v)
            {
                case "" or "default" when allowDefault: platform = ""; return null;
                case "standalone": platform = "Standalone"; return null;
                case "android": platform = "Android"; return null;
                case "ios": platform = "iOS"; return null;
                case "webgl" or "web": platform = Web; return null;
                default: return $"platform: '{v}' ({(allowDefault ? "default, " : "")}standalone, web, android, ios)";
            }
        }

        private void CopyChangesFrom(AudioImportPreset p)
        {
            if (!p.IsDefaultTarget) { platform = p.platform; clearOverride = p.clearOverride; }
            if (p.setLoadType) { setLoadType = true; loadType = p.loadType; }
            if (p.setFormat) { setFormat = true; format = p.format; }
            if (p.setQuality) { setQuality = true; quality = p.quality; }
            if (p.setSampleRate) { setSampleRate = true; sampleRateSetting = p.sampleRateSetting; sampleRate = p.sampleRate; }
            if (p.setPreload) { setPreload = true; preload = p.preload; }
            if (p.setMono) { setMono = true; mono = p.mono; }
            if (p.setNormalize) { setNormalize = true; normalize = p.normalize; }
            if (p.setBackground) { setBackground = true; loadInBackground = p.loadInBackground; }
            if (p.setAmbisonic) { setAmbisonic = true; ambisonic = p.ambisonic; }
            if (p.followDesktop) followDesktop = true;
        }

        private static string ParseBool(string value, out bool result, ref bool flag, string key)
        {
            flag = true;
            switch (value.Trim().ToLowerInvariant())
            {
                case "1": case "true": case "on": case "yes": result = true; return null;
                case "0": case "false": case "off": case "no": result = false; return null;
                default: result = false; return $"{key}: '{value}' (0/1)";
            }
        }
    }
}
