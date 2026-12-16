using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using Unity.Scripting.LifecycleManagement;
using Debug = UnityEngine.Debug;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Warms the Web shader variants listed by ShaderWarmupBuilder (IRON MAW/Rendering/Shader Warmup/Build Collections)
    /// by DRAWING each one: a quad with the variant's keywords and pass into a tiny offscreen target, so the browser
    /// compiles it under the loading screen instead of freezing on the first sight of an object.
    ///
    /// Why not GraphicsStateCollection.WarmUp: on WebGL it falls back to Unity's variant warmup, which on a cold Chrome
    /// cache cost 79 s with single frames of 7-21 s (vs ~0.4 s per variant for a natural first draw), and Relay drops
    /// after ~10 s of stall. The collections are only the variant list here.
    ///
    ///   - Light variants (cheap) trickle one every few smooth frames from boot (menu idle time);
    ///   - BeginAggressive (dispatch) warms the rest: light ones up to a frame budget, at most one heavy one per frame,
    ///     so frames stay ~0.5 s on a cold cache and the spinner and network links live.
    /// Card: project_iron_maw_shader_warmup.
    /// </summary>
    public sealed class ShaderWarmupService : MonoBehaviour, IShaderWarmupService
    {
        [Tooltip("Cheap variants (post FX, UI, unlit, shadow casters): trickled in the menu. Built by ShaderWarmupBuilder.")]
        [SerializeField] private GraphicsStateCollection _light;
        [Tooltip("Expensive variants (lit PSX ForwardLit, volumetric fog): only under the loading screen. Built by ShaderWarmupBuilder.")]
        [SerializeField] private GraphicsStateCollection _heavy;
        [Tooltip("Master switch for WebGL (the only platform the collections are built for).")]
        [SerializeField] private bool _enabledOnWeb = true;
        [Tooltip("Instanced variants (scatter) go last. Off = never warmed here (they compile on first sight).")]
        [SerializeField] private bool _warmInstanced = true;

        [Header("Menu trickle (Light only)")]
        [Tooltip("A trickle step runs only after a frame at least this fast, so it never stacks on an existing hitch.")]
        [SerializeField] private float _trickleMaxFrameSeconds = 1f / 30f;
        [Tooltip("Frames between two trickle steps (each step = one variant).")]
        [SerializeField, Min(1)] private int _trickleFrameGap = 3;
        // No heavy variants in the menu: tried (one ~0.4 s hitch every 2 s) and rejected by the user as unbearable,
        // worse on weak devices. Heavy ones only under the loading screen.

        [Header("Loading screen (aggressive)")]
        [Tooltip("Light variants per frame stop at this much measured compile time. Heavy ones: one per frame.")]
        [SerializeField, Min(1f)] private float _aggressiveBudgetMs = 120f;
        [Tooltip("Rendered frames to wait after BeginAggressive, so the loading view is fully on screen before the first stall.")]
        [SerializeField, Min(0)] private int _aggressiveDelayFrames = 3;

        [Header("Diagnostics")]
        [Tooltip("Logs a variant whose draw took at least this long, or whose following frame did.")]
        [SerializeField] private float _slowLogMs = 300f;

        private struct Item
        {
            public Shader Shader;
            public int Pass;
            public LocalKeyword[] Keywords;
            public bool Heavy;
            public bool Instanced;
            public bool DepthOnly;
        }

        // Set by the engine per draw, never by hand: instanced variants are drawn instanced instead.
        [NoAutoStaticsCleanup]
        private static readonly HashSet<string> DrawModeKeywords = new() { "INSTANCING_ON", "DOTS_INSTANCING_ON", "PROCEDURAL_INSTANCING_ON" };

        private readonly List<Item> _items = new();
        private readonly Dictionary<Shader, Material> _materials = new();
        private readonly Dictionary<Shader, LocalKeyword[]> _keywordSpaces = new();
        private readonly List<(GlobalKeyword Keyword, bool WasOn)> _restore = new();
        private readonly HashSet<string> _variantKeywords = new();
        private readonly Matrix4x4[] _instanceMatrices = { Matrix4x4.identity, Matrix4x4.identity };
        private readonly Stopwatch _clock = new();

        private int _next;
        private int _lightCount;
        private bool _applies;
        private bool _aggressiveRunning;
        private int _lastTrickleFrame;
        private double _trickleMs;
        private int _lastWarmFrame = -1;
        private string _lastWarmLabel;
        private int _failures;

        private Mesh _mesh;
        private RenderTexture _colorTarget;
        private RenderTexture _depthTarget;
        private CommandBuffer _cmd;

        public bool IsComplete => !_applies || _next >= _items.Count;

        public float Progress => !_applies || _items.Count == 0 ? 1f : (float)_next / _items.Count;

        private void Awake()
        {
            bool web = Application.platform == RuntimePlatform.WebGLPlayer && SystemInfo.graphicsDeviceType == GraphicsDeviceType.OpenGLES3;
            if (web && _enabledOnWeb)
            {
                if (_light == null || _heavy == null)
                    Debug.LogError($"[{nameof(ShaderWarmupService)}] Collections missing (light {_light != null}, heavy {_heavy != null}): run IRON MAW/Rendering/Shader Warmup/Build Collections.");
                CollectItems();
            }
            _applies = _items.Count > 0;
            Debug.Log($"[{nameof(ShaderWarmupService)}] {(_applies ? "On" : "Off")}: device {SystemInfo.graphicsDeviceType}, " +
                      $"light {_lightCount}, heavy {_items.Count - _lightCount} variants (draw warmup).");
        }

        private void CollectItems()
        {
            var variants = new List<GraphicsStateCollection.ShaderVariant>();
            var heavyInstanced = new List<Item>();
            var lightModeTag = new ShaderTagId("LightMode"); // not a static: ShaderTagId may not be built in a constructor
            int skipped = 0;
            foreach (var (collection, heavy) in new[] { (_light, false), (_heavy, true) })
            {
                if (collection == null) continue;
                variants.Clear();
                collection.GetVariants(variants);
                foreach (var v in variants)
                {
                    if (v.shader == null || v.passId.SubshaderIndex != 0) { skipped++; continue; }
                    bool instanced = Array.Exists(v.keywords, k => k.name == "INSTANCING_ON");
                    if (instanced && !_warmInstanced) { skipped++; continue; }
                    int pass = (int)v.passId.PassIndex;
                    string lightMode = v.shader.FindPassTagValue(pass, lightModeTag).name;
                    var item = new Item
                    {
                        Shader = v.shader, Pass = pass, Keywords = v.keywords, Heavy = heavy, Instanced = instanced,
                        DepthOnly = lightMode == "ShadowCaster" || lightMode == "DepthOnly",
                    };
                    // Instanced heavy ones last: the old warmup stalled right after them; this isolates them in the log.
                    if (heavy && instanced) heavyInstanced.Add(item);
                    else _items.Add(item);
                }
                if (!heavy) _lightCount = _items.Count;
            }
            _items.AddRange(heavyInstanced);
            if (skipped > 0)
                Debug.Log($"[{nameof(ShaderWarmupService)}] Skipped {skipped} variants (missing shader, non-zero subshader or instancing off).");
        }

        private void Update()
        {
            if (!_applies) return;

            // The stall of a browser compile may land in the next frame, outside the measured draw.
            if (_lastWarmFrame == Time.frameCount - 1 && Time.unscaledDeltaTime * 1000f >= _slowLogMs)
                Debug.LogWarning($"[{nameof(ShaderWarmupService)}] Frame after warming '{_lastWarmLabel}' took {Time.unscaledDeltaTime * 1000f:0} ms.");

            if (_aggressiveRunning || _next >= _lightCount) return;
            if (Time.unscaledDeltaTime > _trickleMaxFrameSeconds || Time.frameCount - _lastTrickleFrame < _trickleFrameGap) return;

            _lastTrickleFrame = Time.frameCount;
            _trickleMs += WarmNext();
            if (_next >= _lightCount)
                Debug.Log($"[{nameof(ShaderWarmupService)}] Light trickle done: {_lightCount} variants, {_trickleMs:0} ms of draw.");
        }

        public void BeginAggressive()
        {
            if (!_applies || _aggressiveRunning || IsComplete) return;
            RunAggressiveAsync().Forget();
        }

        private async UniTaskVoid RunAggressiveAsync()
        {
            _aggressiveRunning = true;
            var ct = destroyCancellationToken;
            float startProgress = Progress;
            float start = Time.realtimeSinceStartup;
            double drawMs = 0;
            int frames = 0;
            try
            {
                await UniTask.DelayFrame(_aggressiveDelayFrames, PlayerLoopTiming.Update, ct);
                while (!IsComplete)
                {
                    double frameMs = 0;
                    bool heavyDone = false;
                    while (!IsComplete && frameMs < _aggressiveBudgetMs && !heavyDone)
                    {
                        heavyDone = _items[_next].Heavy;
                        frameMs += WarmNext();
                    }
                    drawMs += frameMs;
                    frames++;
                    await UniTask.Yield(PlayerLoopTiming.Update, ct);
                }
                Debug.Log($"[{nameof(ShaderWarmupService)}] Aggressive done: {startProgress:P0} -> 100% in {Time.realtimeSinceStartup - start:0.0} s " +
                          $"({drawMs:0} ms of draw over {frames} frames; {_items.Count} variants, {_failures} failed).");
            }
            catch (OperationCanceledException)
            {
                // Service destroyed (app quit): nothing to finish.
            }
            catch (Exception e)
            {
                Debug.LogException(new InvalidOperationException($"[{nameof(ShaderWarmupService)}] Aggressive warmup failed at {Progress:P0}.", e));
                _next = _items.Count; // never hold the loading screen on a broken warmup
            }
            finally
            {
                _aggressiveRunning = false;
            }
        }

        /// <summary>Draws the next variant; returns the milliseconds the draw took on the main thread.</summary>
        private double WarmNext()
        {
            Item item = _items[_next++];
            _clock.Restart();
            try
            {
                Draw(item);
            }
            catch (Exception e)
            {
                _failures++;
                Debug.LogException(new InvalidOperationException($"[{nameof(ShaderWarmupService)}] Warming {Label(item)} failed.", e));
            }
            _clock.Stop();

            double ms = _clock.Elapsed.TotalMilliseconds;
            _lastWarmFrame = Time.frameCount;
            _lastWarmLabel = Label(item);
            if (ms >= _slowLogMs)
                Debug.Log($"[{nameof(ShaderWarmupService)}] Slow variant {ms:0} ms: {_lastWarmLabel}");
            return ms;
        }

        private void Draw(Item item)
        {
            EnsureResources();

            if (!_materials.TryGetValue(item.Shader, out var material))
            {
                material = new Material(item.Shader) { name = "ShaderWarmup " + item.Shader.name, hideFlags = HideFlags.DontSave, enableInstancing = true };
                _materials.Add(item.Shader, material);
            }
            if (!_keywordSpaces.TryGetValue(item.Shader, out var space))
            {
                space = item.Shader.keywordSpace.keywords;
                _keywordSpaces.Add(item.Shader, space);
            }

            _variantKeywords.Clear();
            foreach (var k in item.Keywords) _variantKeywords.Add(k.name);

            _restore.Clear();
            try
            {
                foreach (var k in space)
                {
                    if (DrawModeKeywords.Contains(k.name)) continue;
                    bool on = _variantKeywords.Contains(k.name);
                    if (k.isOverridable)
                    {
                        // Global state wins over the material for overridable keywords: set it, put it back after.
                        var global = GlobalKeyword.Create(k.name);
                        bool was = Shader.IsKeywordEnabled(global);
                        if (was == on) continue;
                        _restore.Add((global, was));
                        Shader.SetKeyword(global, on);
                    }
                    else
                        material.SetKeyword(k, on);
                }

                _cmd.Clear();
                _cmd.SetRenderTarget(item.DepthOnly ? _depthTarget : _colorTarget);
                _cmd.ClearRenderTarget(true, !item.DepthOnly, Color.clear);
                if (item.Instanced)
                    _cmd.DrawMeshInstanced(_mesh, 0, material, item.Pass, _instanceMatrices);
                else
                    _cmd.DrawMesh(_mesh, Matrix4x4.identity, material, 0, item.Pass);
                Graphics.ExecuteCommandBuffer(_cmd);
            }
            finally
            {
                foreach (var (keyword, was) in _restore) Shader.SetKeyword(keyword, was);
            }
        }

        private void EnsureResources()
        {
            if (_cmd != null) return;
            _cmd = new CommandBuffer { name = "Shader Warmup" };
            _colorTarget = new RenderTexture(new RenderTextureDescriptor(8, 8, GraphicsFormat.R8G8B8A8_UNorm, GraphicsFormat.D24_UNorm_S8_UInt))
                { name = "ShaderWarmup Color", hideFlags = HideFlags.DontSave };
            _depthTarget = new RenderTexture(new RenderTextureDescriptor(8, 8, GraphicsFormat.None, GraphicsFormat.D24_UNorm_S8_UInt))
                { name = "ShaderWarmup Depth", hideFlags = HideFlags.DontSave };
            _colorTarget.Create();
            _depthTarget.Create();

            // Every attribute a game mesh may feed (atlas UV2, wind/vertex color, normal maps), so no input is missing.
            _mesh = new Mesh { name = "ShaderWarmup Quad", hideFlags = HideFlags.DontSave };
            _mesh.SetVertices(new[] { new Vector3(-1f, -1f, 0.5f), new Vector3(-1f, 1f, 0.5f), new Vector3(1f, 1f, 0.5f), new Vector3(1f, -1f, 0.5f) });
            _mesh.SetNormals(new[] { Vector3.back, Vector3.back, Vector3.back, Vector3.back });
            _mesh.SetTangents(new[] { new Vector4(1f, 0f, 0f, 1f), new Vector4(1f, 0f, 0f, 1f), new Vector4(1f, 0f, 0f, 1f), new Vector4(1f, 0f, 0f, 1f) });
            _mesh.SetColors(new[] { Color.white, Color.white, Color.white, Color.white });
            var uv = new[] { new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f) };
            for (int channel = 0; channel < 4; channel++) _mesh.SetUVs(channel, uv);
            _mesh.SetTriangles(new[] { 0, 1, 2, 0, 2, 3 }, 0);
            _mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 10f);
        }

        private string Label(Item item)
        {
            string pass = _materials.TryGetValue(item.Shader, out var m) ? m.GetPassName(item.Pass) : item.Pass.ToString();
            return $"{item.Shader.name} | {pass} | {string.Join(" ", Array.ConvertAll(item.Keywords, k => k.name))}";
        }

        private void OnDestroy()
        {
            foreach (var material in _materials.Values) Destroy(material);
            _materials.Clear();
            if (_mesh != null) Destroy(_mesh);
            if (_colorTarget != null) _colorTarget.Release();
            if (_depthTarget != null) _depthTarget.Release();
            _cmd?.Release();
        }
    }
}
