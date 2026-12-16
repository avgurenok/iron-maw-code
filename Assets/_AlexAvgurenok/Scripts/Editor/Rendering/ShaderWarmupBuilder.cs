using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Unity.Netcode;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Builds the Web shader warmup collections (GraphicsStateCollection assets) that ShaderWarmupService warms in the menu
/// (Light) and under the loading screen (Heavy). On WebGL a GSC falls back to plain variant warmup, so a variant is
/// (shader, pass, keywords) and the cost is the browser's synchronous compile+link (ANGLE -> D3D11 on Windows).
///
/// Sources:
///   1. RECORDED variants (exact): "Uploaded shader variant to the GPU driver" lines of Development Web builds
///      (Graphics Settings "Log Shader Compilation" on), imported from saved browser logs into RecordedVariants.tsv.
///      Cost = the max logged time (a warm Chrome program cache logs near zero, so max = cold cost).
///   2. PREDICTED variants: every material that ships (build scenes, Resources, preloaded, network prefab lists,
///      Addressables) whose shader+pass was recorded at least once. Keywords = the material's local keywords valid for
///      that pass + each set of GLOBAL keywords recorded for that shader+pass (URP sets them per frame, e.g.
///      _CLUSTER_LIGHT_LOOP). Draw-mode keywords (INSTANCING_ON, LOD_FADE_CROSSFADE) are never predicted: SRP Batcher
///      draws ignore material instancing, so only recorded instanced draws (chunk scatter) get INSTANCING_ON.
/// Light = cost below HeavyCostMs (post FX, UI, unlit, shadow casters): safe to trickle in the menu.
/// Heavy = lit PSX ForwardLit, VF2 fog...: ~0.4 s of frozen frame each on Web, only under the loading screen.
/// Report: Temp/ShaderWarmupReport.txt. See memory card project_iron_maw_shader_warmup.
/// </summary>
public static class ShaderWarmupBuilder
{
    public const string Folder = "Assets/_AlexAvgurenok/Settings/Rendering/ShaderWarmup";
    public const string RecordsPath = Folder + "/RecordedVariants.tsv";
    public const string LightPath = Folder + "/ShaderWarmup_Light.graphicsstate";
    public const string HeavyPath = Folder + "/ShaderWarmup_Heavy.graphicsstate";
    private const string ReportPath = "Temp/ShaderWarmupReport.txt";
    private const string DefaultLogFolder = "Temp/Logs";
    private const float HeavyCostMs = 100f;

    private static readonly HashSet<string> DrawModeKeywords = new() { "INSTANCING_ON", "LOD_FADE_CROSSFADE", "DOTS_INSTANCING_ON" };

    private static readonly Regex LogLine = new(
        @"Uploaded shader variant to the GPU driver: (?<shader>.+?) \(instance [^)]*\), pass: (?<pass>.+?), stage: [^,]+, keywords (?<kw>.+?), time: (?<ms>[0-9.eE+\-]+) ms",
        RegexOptions.Compiled);

    private sealed class Record
    {
        public string Shader, Pass;
        public string[] Keywords;   // sorted
        public float CostMs;
        public int Order;           // first-seen order across imports: load-time variants come first
        public string Key => Shader + "|" + Pass + "|" + string.Join(" ", Keywords);
    }

    // ---------------------------------------------------------------- menus

    [MenuItem("IRON MAW/Rendering/Shader Warmup/Import Web Logs (Temp-Logs)")]
    private static void ImportMenu() => Debug.Log(ImportWebLogs(DefaultLogFolder));

    [MenuItem("IRON MAW/Rendering/Shader Warmup/Build Collections")]
    private static void BuildMenu() => Debug.Log(Build());

    // ---------------------------------------------------------------- import

    /// <summary>Merges every "Uploaded shader variant" line of folder's webgl-console*.log files (else all *.log/*.txt) into RecordedVariants.tsv.</summary>
    public static string ImportWebLogs(string folder)
    {
        if (!Directory.Exists(folder)) return $"[ShaderWarmup] No log folder '{folder}'.";
        var records = LoadRecords();
        int nextOrder = records.Count == 0 ? 0 : records.Values.Max(r => r.Order) + 1;
        int lines = 0, added = 0, raised = 0;
        // Project Logs/ also holds the Editor's own locked logs: read only the web console captures there.
        var files = Directory.GetFiles(folder, "webgl-console*.log");
        if (files.Length == 0) files = Directory.GetFiles(folder, "*.log").Concat(Directory.GetFiles(folder, "*.txt")).ToArray();
        files = files.OrderBy(File.GetLastWriteTimeUtc).ToArray();
        foreach (string file in files)
        foreach (string line in File.ReadLines(file))
        {
            var m = LogLine.Match(line);
            if (!m.Success) continue;
            lines++;
            if (!float.TryParse(m.Groups["ms"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float ms))
            {
                Debug.LogError($"[ShaderWarmup] Bad time '{m.Groups["ms"].Value}' in {file}: {line}");
                continue;
            }
            string kw = m.Groups["kw"].Value.Trim();
            var r = new Record
            {
                Shader = m.Groups["shader"].Value.Trim(),
                Pass = m.Groups["pass"].Value.Trim(),
                Keywords = kw == "<no keywords>" ? Array.Empty<string>() : kw.Split(' ', StringSplitOptions.RemoveEmptyEntries).OrderBy(k => k, StringComparer.Ordinal).ToArray(),
                CostMs = ms,
                Order = nextOrder,
            };
            if (records.TryGetValue(r.Key, out var old))
            {
                if (ms > old.CostMs) { old.CostMs = ms; raised++; }
            }
            else
            {
                records[r.Key] = r;
                nextOrder++;
                added++;
            }
        }
        SaveRecords(records.Values);
        return $"[ShaderWarmup] Imported {files.Length} files, {lines} variant lines: +{added} new, {raised} costs raised, {records.Count} recorded total -> {RecordsPath}";
    }

    private static Dictionary<string, Record> LoadRecords()
    {
        var map = new Dictionary<string, Record>();
        if (!File.Exists(RecordsPath)) return map;
        foreach (string line in File.ReadAllLines(RecordsPath))
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var c = line.Split('\t');
            if (c.Length < 5)
            {
                Debug.LogError($"[ShaderWarmup] Bad record line in {RecordsPath}: '{line}'");
                continue;
            }
            var r = new Record
            {
                Order = int.Parse(c[0], CultureInfo.InvariantCulture),
                CostMs = float.Parse(c[1], CultureInfo.InvariantCulture),
                Shader = c[2],
                Pass = c[3],
                Keywords = c[4].Split(' ', StringSplitOptions.RemoveEmptyEntries),
            };
            map[r.Key] = r;
        }
        return map;
    }

    private static void SaveRecords(IEnumerable<Record> records)
    {
        Directory.CreateDirectory(Folder);
        var sb = new StringBuilder("# order\tcostMs\tshader\tpass\tkeywords   (ShaderWarmupBuilder.ImportWebLogs; edit only to delete stale rows)\n");
        foreach (var r in records.OrderBy(r => r.Order))
            sb.Append(r.Order).Append('\t').Append(r.CostMs.ToString("0.#", CultureInfo.InvariantCulture)).Append('\t')
              .Append(r.Shader).Append('\t').Append(r.Pass).Append('\t').Append(string.Join(" ", r.Keywords)).Append('\n');
        File.WriteAllText(RecordsPath, sb.ToString());
        AssetDatabase.ImportAsset(RecordsPath);
    }

    // ---------------------------------------------------------------- build

    private sealed class Variant
    {
        public Shader Shader;
        public PassIdentifier Pass;
        public string ShaderName, PassName;
        public LocalKeyword[] Keywords;
        public string[] KeywordNames; // sorted
        public float CostMs;
        public bool Recorded;
        public int Order;
        public string Source;
        public string Key => ShaderName + "|" + PassName + "|" + string.Join(" ", KeywordNames);
    }

    public static string Build()
    {
        var records = LoadRecords();
        if (records.Count == 0) return $"[ShaderWarmup] No records in {RecordsPath}: import Development Web build logs first.";

        var report = new StringBuilder();
        var variants = new Dictionary<string, Variant>();
        var missingShaders = new SortedSet<string>();
        var droppedKeywords = new SortedSet<string>();

        var materials = CollectShippingMaterials(out int rootCount);
        var shippingShaders = new HashSet<string>(materials.Where(m => m.shader != null).Select(m => m.shader.name));
        var staleShaders = new SortedSet<string>();

        // 1. Recorded.
        foreach (var r in records.Values.OrderBy(r => r.Order))
        {
            var shader = Shader.Find(r.Shader);
            if (shader == null) { missingShaders.Add(r.Shader); continue; }
            // A stock URP surface shader no shipping material uses anymore (converted to PSX Lit): a collection entry
            // would pull it back into the build. URP's Hidden/ shaders (post FX, blits) stay.
            if (!shippingShaders.Contains(r.Shader) && !r.Shader.StartsWith("Hidden/", StringComparison.Ordinal) &&
                AssetDatabase.GetAssetPath(shader).StartsWith("Packages/com.unity.render-pipelines.universal/", StringComparison.Ordinal))
            {
                staleShaders.Add(r.Shader);
                continue;
            }
            if (!TryFindPass(shader, r.Pass, out var pass)) { missingShaders.Add($"{r.Shader} / pass {r.Pass}"); continue; }
            var v = MakeVariant(shader, pass, r.Shader, r.Pass, r.Keywords, droppedKeywords);
            v.CostMs = r.CostMs;
            v.Recorded = true;
            v.Order = r.Order;
            v.Source = "log";
            variants.TryAdd(v.Key, v);
        }

        // Global keyword sets recorded per shader+pass, and costs for predictions.
        var globalSets = new Dictionary<string, HashSet<string>>();
        var costs = new Dictionary<string, List<float>>();
        foreach (var v in variants.Values)
        {
            string sp = v.ShaderName + "|" + v.PassName;
            var globals = v.Keywords.Where(k => k.isOverridable && !DrawModeKeywords.Contains(k.name)).Select(k => k.name).OrderBy(k => k, StringComparer.Ordinal);
            if (!globalSets.TryGetValue(sp, out var set)) globalSets[sp] = set = new HashSet<string>();
            set.Add(string.Join(" ", globals));
            string ck = CostKey(v.ShaderName, v.PassName, v.KeywordNames);
            if (!costs.TryGetValue(ck, out var list)) costs[ck] = list = new List<float>();
            list.Add(v.CostMs);
        }

        // Local keyword sets seen ONLY in instanced draws (chunk scatter materials): no plain-draw prediction for them,
        // a lit plain variant nobody draws would cost ~0.4 s of loading for nothing.
        var plainLocals = new HashSet<string>();
        var instancedLocals = new HashSet<string>();
        foreach (var v in variants.Values)
        {
            string lk = LocalsKey(v.ShaderName, v.PassName, v.Keywords);
            (v.KeywordNames.Contains("INSTANCING_ON") ? instancedLocals : plainLocals).Add(lk);
        }

        // Shaders never recorded (rare events: Owl/Hunter Fog Pierce, Black Hole, Starfall): warm the passes whose
        // LightMode was recorded for some other shader, with the global keywords that were ON in every recorded
        // variant whose pass declares them (_CLUSTER_LIGHT_LOOP, _ADDITIONAL_LIGHT_SHADOWS...).
        var recordedLightModes = new HashSet<string>(variants.Values.Select(v => LightMode(v.Shader, v.Pass)));
        var lightModeCosts = new Dictionary<string, List<float>>();
        foreach (var v in variants.Values)
        {
            string lm = LightMode(v.Shader, v.Pass);
            if (!lightModeCosts.TryGetValue(lm, out var list)) lightModeCosts[lm] = list = new List<float>();
            list.Add(v.CostMs);
        }
        var globalOn = new Dictionary<string, int>();
        var globalOff = new Dictionary<string, int>();
        foreach (var v in variants.Values)
        foreach (var k in ShaderUtil.GetPassKeywords(v.Shader, v.Pass))
        {
            if (!k.isOverridable || DrawModeKeywords.Contains(k.name)) continue;
            var dict = v.KeywordNames.Contains(k.name) ? globalOn : globalOff;
            dict[k.name] = dict.GetValueOrDefault(k.name) + 1;
        }
        var alwaysOnGlobals = new HashSet<string>(globalOn.Keys.Where(k => !globalOff.ContainsKey(k)));
        var recordedShaders = new HashSet<string>(variants.Values.Select(v => v.ShaderName));

        // 2. Predicted from shipping materials.
        int predictedAdded = 0, materialsUsed = 0, skippedInstancedOnly = 0;
        var unpredictedShaders = new SortedDictionary<string, int>();
        var generalizedShaders = new SortedSet<string>();
        int order = variants.Count == 0 ? 0 : variants.Values.Max(v => v.Order) + 1;
        foreach (var mat in materials)
        {
            var shader = mat.shader;
            if (shader == null) continue;
            bool any = false;
            bool shaderRecorded = recordedShaders.Contains(shader.name);
            foreach (var (passName, pass) in EnumeratePasses(shader))
            {
                var passKeywordSet = ShaderUtil.GetPassKeywords(shader, pass);
                if (!globalSets.TryGetValue(shader.name + "|" + passName, out var sets))
                {
                    if (shaderRecorded || !recordedLightModes.Contains(LightMode(shader, pass))) continue;
                    var frame = passKeywordSet.Where(k => k.isOverridable && alwaysOnGlobals.Contains(k.name)).Select(k => k.name).OrderBy(k => k, StringComparer.Ordinal);
                    sets = new HashSet<string> { string.Join(" ", frame) };
                    generalizedShaders.Add(shader.name);
                }
                any = true;
                var passKeywords = new HashSet<string>(passKeywordSet.Select(k => k.name));
                var localKws = mat.enabledKeywords.Where(k => !k.isOverridable && passKeywords.Contains(k.name) && !DrawModeKeywords.Contains(k.name)).ToArray();
                string lk = LocalsKey(shader.name, passName, localKws);
                if (instancedLocals.Contains(lk) && !plainLocals.Contains(lk)) { skippedInstancedOnly++; continue; }
                var locals = localKws.Select(k => k.name);
                foreach (string globals in sets)
                {
                    var names = locals.Concat(globals.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Distinct().ToArray();
                    var v = MakeVariant(shader, pass, shader.name, passName, names, droppedKeywords);
                    if (variants.ContainsKey(v.Key)) continue;
                    v.CostMs = PredictCost(costs, lightModeCosts, LightMode(shader, pass), v.ShaderName, v.PassName, v.KeywordNames);
                    v.Order = order++;
                    v.Source = "material " + AssetDatabase.GetAssetPath(mat);
                    variants.Add(v.Key, v);
                    predictedAdded++;
                }
            }
            if (any) materialsUsed++;
            else unpredictedShaders[shader.name] = unpredictedShaders.GetValueOrDefault(shader.name) + 1;
        }

        // 3. Write the two collections.
        var all = variants.Values.OrderBy(v => v.Order).ToList();
        var light = all.Where(v => v.CostMs < HeavyCostMs).ToList();
        var heavy = all.Where(v => v.CostMs >= HeavyCostMs).ToList();
        WriteCollection(LightPath, light);
        WriteCollection(HeavyPath, heavy);
        WirePersistent();

        // 4. Report.
        report.AppendLine($"Shader warmup build {DateTime.Now:yyyy-MM-dd HH:mm}");
        report.AppendLine($"records {records.Count}, shipping materials {materials.Count} (roots {rootCount}), used for prediction {materialsUsed}, predicted +{predictedAdded}, " +
                          $"skipped instanced-only {skippedInstancedOnly}");
        report.AppendLine("Always-on globals: " + string.Join(" ", alwaysOnGlobals.OrderBy(k => k)) + " | recorded LightModes: " + string.Join(" ", recordedLightModes.OrderBy(k => k)));
        if (generalizedShaders.Count > 0) report.AppendLine("Never recorded, warmed with always-on globals (verify in a DEBUG web log): " + string.Join("; ", generalizedShaders));
        report.AppendLine($"LIGHT {light.Count} variants, ~{light.Sum(v => v.CostMs):0} ms | HEAVY {heavy.Count} variants, ~{heavy.Sum(v => v.CostMs):0} ms (costs = cold first-session logs)");
        if (staleShaders.Count > 0) report.AppendLine("STALE (stock URP shader no shipping material uses; records skipped): " + string.Join("; ", staleShaders));
        if (missingShaders.Count > 0) report.AppendLine("MISSING (recorded but not found in project): " + string.Join("; ", missingShaders));
        if (droppedKeywords.Count > 0) report.AppendLine("DROPPED keywords (not in the shader's keyword space): " + string.Join("; ", droppedKeywords));
        report.AppendLine("Shaders of shipping materials never recorded (no global keyword info -> not warmed; record them in a DEBUG web session):");
        foreach (var kv in unpredictedShaders) report.AppendLine($"  {kv.Value,4} x {kv.Key}");
        foreach (var (title, list) in new[] { ("HEAVY", heavy), ("LIGHT", light) })
        {
            report.AppendLine($"--- {title}");
            foreach (var v in list)
                report.AppendLine($"{v.CostMs,6:0} ms {(v.Recorded ? "rec " : "pred")} {v.ShaderName} | {v.PassName} | {string.Join(" ", v.KeywordNames)}{(v.Recorded ? "" : "   <- " + v.Source)}");
        }
        File.WriteAllText(ReportPath, report.ToString());

        return $"[ShaderWarmup] LIGHT {light.Count} (~{light.Sum(v => v.CostMs):0} ms), HEAVY {heavy.Count} (~{heavy.Sum(v => v.CostMs):0} ms); " +
               $"recorded {all.Count(v => v.Recorded)}, predicted {predictedAdded}; missing {missingShaders.Count}, " +
               $"unrecorded shaders {unpredictedShaders.Count}. Report: {ReportPath}";
    }

    private static Variant MakeVariant(Shader shader, PassIdentifier pass, string shaderName, string passName, IEnumerable<string> names, SortedSet<string> dropped)
    {
        var kws = new List<LocalKeyword>();
        foreach (string n in names)
        {
            var k = new LocalKeyword(shader, n);
            if (k.isValid) kws.Add(k);
            else dropped.Add($"{shaderName}: {n}");
        }
        kws.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
        return new Variant
        {
            Shader = shader, Pass = pass, ShaderName = shaderName, PassName = passName,
            Keywords = kws.ToArray(), KeywordNames = kws.Select(k => k.name).ToArray(),
        };
    }

    private static string LocalsKey(string shader, string pass, IEnumerable<LocalKeyword> keywords) =>
        shader + "|" + pass + "|" + string.Join(" ", keywords.Where(k => !k.isOverridable && !DrawModeKeywords.Contains(k.name)).Select(k => k.name).OrderBy(k => k, StringComparer.Ordinal));

    // URP draws untagged passes as SRPDefaultUnlit.
    private static string LightMode(Shader shader, PassIdentifier pass)
    {
        string tag = shader.FindPassTagValue((int)pass.SubshaderIndex, (int)pass.PassIndex, new ShaderTagId("LightMode")).name;
        return string.IsNullOrEmpty(tag) ? "SRPDefaultUnlit" : tag;
    }

    // Cost class of a predicted variant: same shader+pass, and for PSX Lit the lit/unlit split that decides the cost.
    private static string CostKey(string shader, string pass, string[] keywords) =>
        shader + "|" + pass + "|" + (keywords.Contains("_PSX_UNLIT") ? "unlit" : "lit");

    private static float PredictCost(Dictionary<string, List<float>> costs, Dictionary<string, List<float>> lightModeCosts,
                                     string lightMode, string shader, string pass, string[] keywords)
    {
        if (costs.TryGetValue(CostKey(shader, pass, keywords), out var list) && list.Count > 0)
            return list.OrderBy(c => c).ElementAt(list.Count / 2);
        var any = costs.Where(kv => kv.Key.StartsWith(shader + "|" + pass + "|", StringComparison.Ordinal)).SelectMany(kv => kv.Value).ToList();
        if (any.Count > 0) return any.OrderBy(c => c).ElementAt(any.Count / 2);
        // Never-recorded shader: median of the same LightMode over all recorded shaders, else assume heavy.
        return lightModeCosts.TryGetValue(lightMode, out var lm) && lm.Count > 0 ? lm.OrderBy(c => c).ElementAt(lm.Count / 2) : HeavyCostMs;
    }

    private static IEnumerable<(string name, PassIdentifier id)> EnumeratePasses(Shader shader)
    {
        // Active subshader only: the trailing ones (Fallback / error shader) are not addressable by PassIdentifier
        // ("Invalid pass identifier" from GetPassKeywords). Ours and TMP/Decal have one real subshader for every platform.
        var data = ShaderUtil.GetShaderData(shader);
        int s = Mathf.Max(0, data.ActiveSubshaderIndex);
        if (s < data.SubshaderCount)
        {
            var sub = data.GetSubshader(s);
            for (int p = 0; p < sub.PassCount; p++)
            {
                string name = sub.GetPass(p).Name;
                if (string.IsNullOrEmpty(name)) name = $"<Unnamed Pass {p}>";
                yield return (name, new PassIdentifier((uint)s, (uint)p));
            }
        }
    }

    // First subshader that has the pass (Unity picks the first supported subshader; ours have one per platform).
    private static bool TryFindPass(Shader shader, string passName, out PassIdentifier id)
    {
        foreach (var (name, pid) in EnumeratePasses(shader))
            if (name == passName) { id = pid; return true; }
        id = default;
        return false;
    }

    /// <summary>ShaderWarmupService on Persistent, holding both collections, registered with the Bootstrapper.</summary>
    private static void WirePersistent()
    {
        var light = AssetDatabase.LoadAssetAtPath<GraphicsStateCollection>(LightPath);
        var heavy = AssetDatabase.LoadAssetAtPath<GraphicsStateCollection>(HeavyPath);
        if (light == null || heavy == null)
        {
            Debug.LogError($"[ShaderWarmup] Collections not loadable (light {light != null}, heavy {heavy != null}); Persistent not wired.");
            return;
        }

        bool wasLoaded = UnityEngine.SceneManagement.SceneManager.GetSceneByPath(PersistentPath).isLoaded;
        var scene = UnityEditor.SceneManagement.EditorSceneManager.OpenScene(PersistentPath, UnityEditor.SceneManagement.OpenSceneMode.Additive);
        try
        {
            var service = scene.GetRootGameObjects()
                .SelectMany(g => g.GetComponentsInChildren<Avgurenok.Gameplay.ShaderWarmupService>(true)).FirstOrDefault();
            if (service == null)
            {
                var go = new GameObject("ShaderWarmupService");
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(go, scene);
                service = go.AddComponent<Avgurenok.Gameplay.ShaderWarmupService>();
            }

            var so = new SerializedObject(service);
            so.FindProperty("_light").objectReferenceValue = light;
            so.FindProperty("_heavy").objectReferenceValue = heavy;
            so.ApplyModifiedPropertiesWithoutUndo();

            var bootstrapper = scene.GetRootGameObjects()
                .SelectMany(g => g.GetComponentsInChildren<MonoBehaviour>(true))
                .FirstOrDefault(m => m != null && m.GetType().Name == "Bootstrapper");
            if (bootstrapper == null)
            {
                Debug.LogError("[ShaderWarmup] No Bootstrapper in Persistent; ShaderWarmupService not registered.");
                return;
            }

            var boot = new SerializedObject(bootstrapper);
            var list = boot.FindProperty("_monoBehaviourServices");
            bool registered = false;
            for (int i = 0; i < list.arraySize; i++)
                registered |= list.GetArrayElementAtIndex(i).FindPropertyRelative("underlyingValue").objectReferenceValue == service;
            if (!registered)
            {
                list.arraySize++;
                list.GetArrayElementAtIndex(list.arraySize - 1).FindPropertyRelative("underlyingValue").objectReferenceValue = service;
                boot.ApplyModifiedPropertiesWithoutUndo();
            }

            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(scene);
            UnityEditor.SceneManagement.EditorSceneManager.SaveScene(scene);
        }
        finally
        {
            if (!wasLoaded) UnityEditor.SceneManagement.EditorSceneManager.CloseScene(scene, true);
        }
    }

    private const string PersistentPath = "Assets/_AlexAvgurenok/Scenes/Persistent.unity";

    private static void WriteCollection(string path, List<Variant> list)
    {
        var gsc = new GraphicsStateCollection
        {
            graphicsDeviceType = GraphicsDeviceType.OpenGLES3,
            runtimePlatform = RuntimePlatform.WebGLPlayer,
            qualityLevelName = QualitySettings.names[QualitySettings.GetQualityLevel()],
        };
        foreach (var v in list)
            if (!gsc.AddVariant(v.Shader, v.Pass, v.Keywords))
                Debug.LogError($"[ShaderWarmup] AddVariant failed: {v.Key}");
        Directory.CreateDirectory(Folder);
        if (!gsc.SaveToFile(path))
            Debug.LogError($"[ShaderWarmup] SaveToFile failed: {path}");
        UnityEngine.Object.DestroyImmediate(gsc);
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
    }

    // Everything that can end up in the player: build scenes, Resources, preloaded assets, network prefab lists, Addressables.
    public static List<Material> CollectShippingMaterials(out int rootCount)
    {
        var roots = new HashSet<string>();
        foreach (var s in EditorBuildSettings.scenes) if (s.enabled) roots.Add(s.path);
        foreach (var o in PlayerSettings.GetPreloadedAssets()) if (o != null) roots.Add(AssetDatabase.GetAssetPath(o));
        foreach (string guid in AssetDatabase.FindAssets("", new[] { "Assets" }))
        {
            string p = AssetDatabase.GUIDToAssetPath(guid);
            if (p.Contains("/Resources/") && !p.Contains("/Editor/") && !AssetDatabase.IsValidFolder(p)) roots.Add(p);
        }
        foreach (string guid in AssetDatabase.FindAssets("t:NetworkPrefabsList"))
        {
            var list = AssetDatabase.LoadAssetAtPath<NetworkPrefabsList>(AssetDatabase.GUIDToAssetPath(guid));
            if (list == null) continue;
            foreach (var np in list.PrefabList) if (np?.Prefab != null) roots.Add(AssetDatabase.GetAssetPath(np.Prefab));
        }
        var settings = AddressableAssetSettingsDefaultObject.Settings;
        if (settings != null)
            foreach (var g in settings.groups)
                if (g != null)
                    foreach (var e in g.entries) roots.Add(e.AssetPath);
        roots.RemoveWhere(string.IsNullOrEmpty);
        rootCount = roots.Count;

        // The walk over-collects editor-only references (URP global settings keep the package Lit.mat as the editor's
        // default material; it is stripped from players). Putting such a material in a collection would drag URP Lit
        // into the build, so the last Web build report has the final say when it exists.
        // A material created or edited after that build is not in the report yet but will ship: keep it (else a new
        // material would need two builds to get warmed).
        var shipped = LastWebBuildMaterials(out DateTime reportTimeUtc);
        var result = new List<Material>();
        foreach (string dep in AssetDatabase.GetDependencies(roots.ToArray(), true))
        {
            if (!dep.EndsWith(".mat", StringComparison.OrdinalIgnoreCase) || dep.Contains("/Editor/")) continue;
            bool keep = shipped == null
                ? !dep.StartsWith("Packages/", StringComparison.Ordinal)
                : shipped.Contains(dep) || (!dep.StartsWith("Packages/", StringComparison.Ordinal) && File.GetLastWriteTimeUtc(dep) > reportTimeUtc);
            if (!keep) continue;
            var m = AssetDatabase.LoadAssetAtPath<Material>(dep);
            if (m != null) result.Add(m);
        }
        return result;
    }

    /// <summary>Source paths of the materials packed by the last WebGL build, or null without such a report.</summary>
    private static HashSet<string> LastWebBuildMaterials(out DateTime reportTimeUtc)
    {
        const string reportPath = "Library/LastBuild.buildreport";
        reportTimeUtc = DateTime.MinValue;
        if (!File.Exists(reportPath)) return null;
        reportTimeUtc = File.GetLastWriteTimeUtc(reportPath);
        var report = UnityEditorInternal.InternalEditorUtility.LoadSerializedFileAndForget(reportPath)
            .OfType<UnityEditor.Build.Reporting.BuildReport>().FirstOrDefault();
        if (report == null || report.summary.platform != BuildTarget.WebGL) return null;
        var set = new HashSet<string>();
        foreach (var pack in report.packedAssets)
        foreach (var a in pack.contents)
            if (a.type == typeof(Material) && !string.IsNullOrEmpty(a.sourceAssetPath)) set.Add(a.sourceAssetPath);
        return set;
    }
}
