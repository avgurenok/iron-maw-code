using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;

namespace Avgurenok.Editor
{
    /// <summary>
    /// After every domain reload: each of our types with an [AutoStaticsCleanup] field must carry the generated
    /// cleanup method. If Unity's codegen skipped a type (it once crashed for the whole Gameplay asmdef, CS8785, and
    /// nothing in it was reset between Play sessions), log a console error so the clean-compile rule catches it.
    /// </summary>
    [InitializeOnLoad]
    internal static class StaticsCleanupGuard
    {
        private const BindingFlags Declared = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public |
                                              BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        static StaticsCleanupGuard() => Check();

        [MenuItem("IRON MAW/Diagnostics/Check Statics Cleanup Codegen")]
        private static void Check()
        {
            List<string> missing = FindMissing();
            if (missing.Count == 0) return;
            Debug.LogError($"[{nameof(StaticsCleanupGuard)}] [AutoStaticsCleanup] codegen did not run for {missing.Count} type(s); " +
                           "their statics survive Play sessions. Look for CS8785 in Library/Bee/tundra.log.json " +
                           "(e.g. an IDisposable Auto field needs '= null'). Types:\n" + string.Join("\n", missing.Take(30)));
        }

        /// <summary>Our types with an [AutoStaticsCleanup] field but no generated cleanup method.</summary>
        public static List<string> FindMissing()
        {
            var missing = new List<string>();
            foreach (Type type in TypeCache.GetFieldsWithAttribute<AutoStaticsCleanupAttribute>()
                         .Select(f => f.DeclaringType).Distinct())
            {
                if (type == null || !type.Assembly.GetName().Name.StartsWith("Avgurenok")) continue;
                if (!type.GetMethods(Declared).Any(m => m.Name.Contains("AutoStaticsCleanup")))
                    missing.Add($"{type.Assembly.GetName().Name}: {type.FullName}");
            }
            return missing;
        }
    }
}
