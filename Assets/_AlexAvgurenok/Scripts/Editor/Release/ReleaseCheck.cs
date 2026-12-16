using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Unity.Netcode;
using UnityEditor;
using UnityEditor.AddressableAssets;

namespace Avgurenok.Editor.Release
{
    public enum AuditSeverity { Pass = 0, Info = 1, Warn = 2, Fail = 3 }

    /// <summary>One line of a check's result. <see cref="Fix"/> is optional: the window shows a button for it.</summary>
    public sealed class AuditFinding
    {
        public AuditSeverity Severity;
        public string Message;
        /// <summary>Asset to ping in the window (project path), or null.</summary>
        public string AssetPath;
        public AuditFix Fix;
    }

    /// <summary>An automatic repair offered next to a finding. Apply returns a short result line.</summary>
    public sealed class AuditFix
    {
        public readonly string Label;
        public readonly Func<string> Apply;
        public AuditFix(string label, Func<string> apply) { Label = label; Apply = apply; }
    }

    /// <summary>
    /// A release-readiness check, found automatically (TypeCache) by <see cref="ReleaseAudit"/>: a new system adds
    /// its guard by declaring one subclass with a parameterless constructor, nothing to register.
    /// Report through the context; an exception counts as FAIL. Keep checks read-only unless <see cref="Mutates"/>.
    /// </summary>
    public abstract class ReleaseCheck
    {
        /// <summary>Group in the window and report, e.g. "Audio". Known groups are listed first, see ReleaseAudit.CategoryOrder.</summary>
        public abstract string Category { get; }
        public abstract string Name { get; }
        /// <summary>What this guards against and what to do on failure; shown as the tooltip.</summary>
        public virtual string Description => "";
        /// <summary>Order inside the category (lower first).</summary>
        public virtual int Order => 0;
        /// <summary>True if Run writes assets (e.g. regenerates data); the window marks it.</summary>
        public virtual bool Mutates => false;
        /// <summary>Slow checks (> ~10 s) are skipped by "Run quick".</summary>
        public virtual bool Slow => false;

        public abstract void Run(ReleaseAuditContext ctx);
    }

    /// <summary>Collects findings of one check and exposes data shared by all checks of one audit run.</summary>
    public sealed class ReleaseAuditContext
    {
        internal readonly List<AuditFinding> Findings = new();
        public readonly ReleaseAuditSession Session;

        internal ReleaseAuditContext(ReleaseAuditSession session) => Session = session;

        public void Pass(string message) => Add(AuditSeverity.Pass, message, null, null);
        public void Info(string message, string asset = null, AuditFix fix = null) => Add(AuditSeverity.Info, message, asset, fix);
        public void Warn(string message, string asset = null, AuditFix fix = null) => Add(AuditSeverity.Warn, message, asset, fix);
        public void Fail(string message, string asset = null, AuditFix fix = null) => Add(AuditSeverity.Fail, message, asset, fix);

        /// <summary>One finding per item, capped; the rest folded into one line of the same severity.</summary>
        public void Each<T>(AuditSeverity severity, IReadOnlyCollection<T> items, Func<T, string> message, Func<T, string> asset = null, int cap = 40)
        {
            int i = 0;
            foreach (T item in items)
            {
                if (i++ == cap)
                {
                    Add(severity, $"... and {items.Count - cap} more", null, null);
                    return;
                }
                Add(severity, message(item), asset?.Invoke(item), null);
            }
        }

        public void Add(AuditSeverity severity, string message, string asset, AuditFix fix) =>
            Findings.Add(new AuditFinding { Severity = severity, Message = message, AssetPath = asset, Fix = fix });
    }

    /// <summary>Lazy data shared by the checks of one run (the dependency walk of the build is the expensive part).</summary>
    public sealed class ReleaseAuditSession
    {
        private HashSet<string> _roots;
        private HashSet<string> _deps;
        private HashSet<string> _dataDeps;

        /// <summary>
        /// Dependencies of everything except Addressable entries = what lands in the player .data (scenes, preloaded,
        /// Resources, network prefabs). An asset meant to stream from a bundle must not be here.
        /// </summary>
        public IReadOnlyCollection<string> PlayerDataDependencies => _dataDeps ??= new HashSet<string>(
            AssetDatabase.GetDependencies(CollectRoots(includeAddressables: false).ToArray(), true), StringComparer.Ordinal);

        /// <summary>
        /// What ships: enabled build scenes, Preloaded Assets, Resources (non-Editor), NetworkPrefabsList prefabs,
        /// Addressable entries. Same roots as ShaderWarmupBuilder.CollectShippingMaterials.
        /// </summary>
        public IReadOnlyCollection<string> ShippingRoots => _roots ??= CollectRoots();

        /// <summary>Recursive dependencies of <see cref="ShippingRoots"/> (over-collects editor-only references).</summary>
        public IReadOnlyCollection<string> ShippingDependencies =>
            _deps ??= new HashSet<string>(AssetDatabase.GetDependencies(ShippingRoots.ToArray(), true), StringComparer.Ordinal);

        public bool Ships(string assetPath) => ((HashSet<string>)ShippingDependencies).Contains(assetPath);

        private static HashSet<string> CollectRoots(bool includeAddressables = true)
        {
            var roots = new HashSet<string>(StringComparer.Ordinal);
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
            if (settings != null && includeAddressables)
                foreach (var g in settings.groups)
                    if (g != null)
                        foreach (var e in g.entries) roots.Add(e.AssetPath);
            roots.RemoveWhere(p => string.IsNullOrEmpty(p) || !File.Exists(p));
            return roots;
        }
    }
}
