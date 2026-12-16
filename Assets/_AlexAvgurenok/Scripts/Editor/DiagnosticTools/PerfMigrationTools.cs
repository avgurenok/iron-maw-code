using Avgurenok.Gameplay;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEditor;
using UnityEngine;

namespace Avgurenok.EditorTools
{
    /// <summary>
    /// One-off prefab migrations for world item dormancy and the reworked frost anomaly. These are operations
    /// that can't be done at runtime and are painful by hand across 17 prefabs and 181 instances.
    ///
    /// Each operation modifies assets and is not reversible in one Undo step: commit or back up first.
    /// The menu is split into separate items on purpose; run them one at a time and check each result.
    /// </summary>
    public static class PerfMigrationTools
    {
        private const string MenuRoot = "IRON MAW/Dev/Perf Migration/";

        /// <summary>
        /// Swaps m_Script on existing NetworkTransform components to DormantNetworkTransform. A script swap
        /// rather than remove/add keeps all NT settings, the component fileID (scene refs and prefab overrides),
        /// and the NetworkBehaviour order inside the NetworkObject, which NGO indexes by position.
        /// Safe because the subclass adds no serialized fields.
        /// </summary>
        [MenuItem(MenuRoot + "1. Held items: NetworkTransform → DormantNetworkTransform")]
        public static void MigrateHeldItemNetworkTransforms()
        {
            MonoScript dormantScript = FindMonoScript(typeof(DormantNetworkTransform));
            if (dormantScript == null)
            {
                Debug.LogError("[PerfMigration] MonoScript for DormantNetworkTransform not found.");
                return;
            }

            int migrated = 0, alreadyOk = 0, skipped = 0;

            foreach (string path in FindPrefabPathsWith<HeldItemBase>())
            {
                GameObject root = PrefabUtility.LoadPrefabContents(path);
                try
                {
                    NetworkTransform[] transforms = root.GetComponentsInChildren<NetworkTransform>(true);
                    bool dirty = false;

                    foreach (NetworkTransform nt in transforms)
                    {
                        if (nt is DormantNetworkTransform) { alreadyOk++; continue; }

                        // Only swap the exact base NetworkTransform; leave subclasses alone.
                        if (nt.GetType() != typeof(NetworkTransform)) { skipped++; continue; }

                        var so = new SerializedObject(nt);
                        so.FindProperty("m_Script").objectReferenceValue = dormantScript;
                        so.ApplyModifiedPropertiesWithoutUndo();

                        migrated++;
                        dirty = true;
                    }

                    if (dirty) PrefabUtility.SaveAsPrefabAsset(root, path);
                }
                finally
                {
                    PrefabUtility.UnloadPrefabContents(root);
                }
            }

            AssetDatabase.SaveAssets();
            Debug.Log($"[PerfMigration] NetworkTransform → DormantNetworkTransform: " +
                      $"migrated {migrated}, already done {alreadyOk}, skipped (non-standard type) {skipped}.");
        }

        /// <summary>
        /// Strips all networking from frost anomaly prefabs: broken components left by the deleted FreezeBurstFX
        /// and the NetworkObject itself. The zone is static and fully described by the scene, so there is nothing
        /// to replicate (see FrostAnomalyZone docs).
        ///
        /// Run AFTER the project compiles with the new FrostAnomalyZone, otherwise Unity still holds the old
        /// type and won't let the NetworkObject be removed.
        /// </summary>
        [MenuItem(MenuRoot + "2. Frost anomaly: strip NetworkObject + missing scripts")]
        public static void StripFrostAnomalyNetworking()
        {
            if (!EditorUtility.DisplayDialog(
                    "Frost anomaly migration",
                    "NetworkObject and broken components (former FreezeBurstFX) will be removed from " +
                    "FrostAnomaly prefabs.\n\nThe zone will no longer be a network object. " +
                    "Make sure the scene has a FreezeBurstDirector.\n\nContinue?",
                    "Migrate", "Cancel"))
                return;

            int prefabs = 0, removedMissing = 0, removedNetworkObjects = 0;

            foreach (string path in FindPrefabPathsWith<FrostAnomalyZone>())
            {
                GameObject root = PrefabUtility.LoadPrefabContents(path);
                try
                {
                    bool dirty = false;

                    foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
                    {
                        int missing = GameObjectUtility.RemoveMonoBehavioursWithMissingScript(t.gameObject);
                        if (missing > 0) { removedMissing += missing; dirty = true; }
                    }

                    foreach (NetworkObject netObj in root.GetComponentsInChildren<NetworkObject>(true))
                    {
                        Object.DestroyImmediate(netObj, true);
                        removedNetworkObjects++;
                        dirty = true;
                    }

                    if (dirty)
                    {
                        PrefabUtility.SaveAsPrefabAsset(root, path);
                        prefabs++;
                    }
                }
                finally
                {
                    PrefabUtility.UnloadPrefabContents(root);
                }
            }

            AssetDatabase.SaveAssets();
            Debug.Log($"[PerfMigration] FrostAnomaly: processed {prefabs} prefabs, " +
                      $"removed {removedMissing} broken components and {removedNetworkObjects} NetworkObjects.");
        }

        [MenuItem(MenuRoot + "5. Held items: SpawnWithObservers OFF (interest management)")]
        public static void DisableSpawnWithObservers() => SetSpawnWithObservers(false);

        [MenuItem(MenuRoot + "5b. Held items: SpawnWithObservers ON (revert)")]
        public static void EnableSpawnWithObservers() => SetSpawnWithObservers(true);

        /// <summary>
        /// Clears (or restores) <c>NetworkObject.SpawnWithObservers</c> on pickup item prefabs.
        ///
        /// With the flag off, an item spawns on the server with no observers and NGO leaves it out of the
        /// scene sync on client connect, which is what overflowed the packet queue. WorldItemInterestService
        /// then hands out visibility by distance in batches.
        ///
        /// Without WorldItemInterestService in the scene NOBODY sees items; these two steps go together.
        /// Item 5b reverts to the old behavior.
        /// </summary>
        private static void SetSpawnWithObservers(bool value)
        {
            if (!EditorUtility.DisplayDialog(
                    "Interest management",
                    value
                        ? "SpawnWithObservers will be ENABLED on item prefabs, reverting to " +
                          "\"everyone sees everything\" and the old connect-time load.\n\nContinue?"
                        : "SpawnWithObservers will be DISABLED on item prefabs.\n\n" +
                          "Make sure the Game scene has a WorldItemInterestService; without it " +
                          "nobody will see items.\n\nContinue?",
                    "Yes", "Cancel"))
                return;

            int changed = 0, prefabs = 0;

            foreach (string path in FindPrefabPathsWith<HeldItemBase>())
            {
                GameObject root = PrefabUtility.LoadPrefabContents(path);
                try
                {
                    bool dirty = false;

                    foreach (NetworkObject netObj in root.GetComponentsInChildren<NetworkObject>(true))
                    {
                        if (netObj.SpawnWithObservers == value) continue;

                        netObj.SpawnWithObservers = value;
                        changed++;
                        dirty = true;
                    }

                    if (dirty)
                    {
                        PrefabUtility.SaveAsPrefabAsset(root, path);
                        prefabs++;
                    }
                }
                finally
                {
                    PrefabUtility.UnloadPrefabContents(root);
                }
            }

            AssetDatabase.SaveAssets();
            Debug.Log($"[PerfMigration] SpawnWithObservers = {value}: changed {changed} NetworkObjects " +
                      $"in {prefabs} prefabs.");
        }

        /// <summary>
        /// Counts what costs CPU every frame in the OPEN scene. Fixes nothing; it's a before/after measurement.
        /// </summary>
        [MenuItem(MenuRoot + "3. Audit open scene (counts only)")]
        public static void AuditOpenScene()
        {
            var report = new System.Text.StringBuilder();
            report.AppendLine("[PerfMigration] Open scene audit:");

            report.AppendLine($"  NetworkObject            : {Object.FindObjectsByType<NetworkObject>(FindObjectsInactive.Include).Length}");
            report.AppendLine($"  NetworkTransform (total) : {Object.FindObjectsByType<NetworkTransform>(FindObjectsInactive.Include).Length}");
            report.AppendLine($"    of which Dormant*      : {Object.FindObjectsByType<DormantNetworkTransform>(FindObjectsInactive.Include).Length}");
            report.AppendLine($"  HeldItemBase             : {Object.FindObjectsByType<HeldItemBase>(FindObjectsInactive.Include).Length}");
            report.AppendLine($"  FrostAnomalyZone         : {Object.FindObjectsByType<FrostAnomalyZone>(FindObjectsInactive.Include).Length}");
            report.AppendLine($"  Rigidbody                : {Object.FindObjectsByType<Rigidbody>(FindObjectsInactive.Include).Length}");
            report.AppendLine($"  AudioSource              : {Object.FindObjectsByType<AudioSource>(FindObjectsInactive.Include).Length}");
            report.AppendLine($"  ParticleSystem           : {Object.FindObjectsByType<ParticleSystem>(FindObjectsInactive.Include).Length}");
            report.AppendLine($"  Animator                 : {Object.FindObjectsByType<Animator>(FindObjectsInactive.Include).Length}");
            report.AppendLine($"  MeshCollider             : {Object.FindObjectsByType<MeshCollider>(FindObjectsInactive.Include).Length}");
            report.AppendLine($"  WorldItemActivationDirector: {Object.FindObjectsByType<WorldItemActivationDirector>(FindObjectsInactive.Include).Length} (exactly 1 required)");
            report.AppendLine($"  FreezeBurstDirector      : {Object.FindObjectsByType<FreezeBurstDirector>(FindObjectsInactive.Include).Length} (exactly 1 required)");

            if (Application.isPlaying)
            {
                HeldItemBase[] items = Object.FindObjectsByType<HeldItemBase>(FindObjectsInactive.Include);
                int dormant = 0, kinematic = 0;
                foreach (HeldItemBase item in items)
                {
                    if (item.IsDormant) dormant++;
                    if (item.TryGetComponent(out Rigidbody body) && body.isKinematic) kinematic++;
                }

                report.AppendLine();
                report.AppendLine("  ── play mode ──");
                report.AppendLine($"  Items dormant            : {dormant} / {items.Length}");
                report.AppendLine($"  Of which Rigidbody kinematic: {kinematic} (should equal dormant + held)");
                report.AppendLine($"  NetworkTransform in NGO tick: {CountTickRegisteredNetworkTransforms()} " +
                                  "← THE KEY NUMBER. Only players, the train and held items should remain (single digits to tens).");

                Collider[] colliders = Object.FindObjectsByType<Collider>(FindObjectsInactive.Include);
                int enabledColliders = 0, enabledMeshColliders = 0;
                foreach (Collider collider in colliders)
                {
                    if (!collider.enabled) continue;
                    enabledColliders++;
                    if (collider is MeshCollider) enabledMeshColliders++;
                }

                report.AppendLine($"  Colliders ENABLED        : {enabledColliders} / {colliders.Length}");
                report.AppendLine($"  Of which MeshCollider    : {enabledMeshColliders}");
            }
            else
            {
                report.AppendLine("  (run in Play Mode to see how many NetworkTransforms actually remain in the NGO tick)");
            }

            Debug.Log(report.ToString());
        }

        /// <summary>
        /// Peeks into NGO's private static registry that drives OnNetworkTick. This is the only honest answer to
        /// "is dormancy really working": NT ticks from here, not from Unity, so scene component counts say nothing.
        /// Returns -1 if the package internals changed.
        /// </summary>
        private static int CountTickRegisteredNetworkTransforms()
        {
            try
            {
                FieldInfo registrationsField = typeof(NetworkTransform).GetField(
                    "s_NetworkTickRegistration", BindingFlags.Static | BindingFlags.NonPublic);
                if (registrationsField?.GetValue(null) is not IDictionary registrations) return -1;

                int total = 0;
                foreach (DictionaryEntry entry in registrations)
                {
                    FieldInfo setField = entry.Value.GetType().GetField(
                        "NetworkTransforms", BindingFlags.Instance | BindingFlags.Public);
                    if (setField?.GetValue(entry.Value) is ICollection set) total += set.Count;
                }

                return total;
            }
            catch (System.Exception)
            {
                return -1;
            }
        }

        private static IEnumerable<string> FindPrefabPathsWith<T>() where T : Component
        {
            var results = new List<string>();

            foreach (string guid in AssetDatabase.FindAssets("t:Prefab", new[] { "Assets" }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (asset != null && asset.GetComponentInChildren<T>(true) != null)
                    results.Add(path);
            }

            return results;
        }

        private static MonoScript FindMonoScript(System.Type type)
        {
            return AssetDatabase.FindAssets($"t:MonoScript {type.Name}")
                .Select(AssetDatabase.GUIDToAssetPath)
                .Select(AssetDatabase.LoadAssetAtPath<MonoScript>)
                .FirstOrDefault(script => script != null && script.GetClass() == type);
        }
    }
}
