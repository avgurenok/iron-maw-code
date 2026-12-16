using System.Collections.Generic;
using System.Reflection;
using System.Text;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Dormancy self-check that works in builds on any peer, since a profiler can't be attached to
    /// every client. Prints a report to the regular log (Player.log in builds).
    ///
    /// Checks exactly what costs per frame: the four Unity messages per item
    /// (HeldItemBase.LateUpdate, HeldItemClipDetector.LateUpdate, TrainRelativeSync.FixedUpdate/LateUpdate)
    /// and the three NGO collections that carry all of its per-frame transform work.
    ///
    /// Not free itself (walks all items with GetComponent), so by default it reports once a few
    /// seconds after start. Keep disabled in release.
    /// </summary>
    [DisallowMultipleComponent]
    public class WorldItemDormancyProbe : MonoBehaviour
    {
        [Tooltip("Seconds after scene start to print the report. The delay matters: items go dormant " +
                 "in OnNetworkSpawn, and the server still has to show them to the client.")]
        [SerializeField, Min(1f)] private float _firstReportDelay = 10f;

        [Tooltip("Repeat every N seconds. 0 = print once and stop.")]
        [SerializeField, Min(0f)] private float _repeatEverySeconds = 0f;

        [Tooltip("How many offender names to log. Zero = numbers only.")]
        [SerializeField, Range(0, 20)] private int _offendersToList = 8;

        private float _timer;
        private bool _reportedOnce;

        private void Awake() => _timer = _firstReportDelay;

        private void Update()
        {
            if (_reportedOnce && _repeatEverySeconds <= 0f) return;

            _timer -= Time.deltaTime;
            if (_timer > 0f) return;

            _timer = _repeatEverySeconds > 0f ? _repeatEverySeconds : float.MaxValue;
            _reportedOnce = true;

            Report();
        }

        private void Report()
        {
            HeldItemBase[] items = FindObjectsByType<HeldItemBase>(FindObjectsInactive.Include);

            int spawned = 0, dormant = 0, live = 0;
            int leakBase = 0, leakClip = 0, leakTrainSync = 0, leakNetRigidbody = 0, leakNt = 0;
            int nonKinematic = 0, notDiscrete = 0, collidersOn = 0;
            var offenders = new List<string>();

            foreach (HeldItemBase item in items)
            {
                if (item.IsSpawned) spawned++;

                // Live items (held, flying, riding a car) must be enabled; counted separately, not as leaks.
                if (!item.IsDormant)
                {
                    live++;
                    continue;
                }

                dormant++;

                bool leaked = false;

                if (item.enabled) { leakBase++; leaked = true; }

                if (item.TryGetComponent(out HeldItemClipDetector clip) && clip.enabled) { leakClip++; leaked = true; }
                if (item.TryGetComponent(out TrainRelativeSync sync) && sync.enabled) { leakTrainSync++; leaked = true; }
                if (item.TryGetComponent(out NetworkRigidbody netRb) && netRb.enabled) { leakNetRigidbody++; leaked = true; }

                if (item.TryGetComponent(out NetworkTransform nt))
                {
                    // For the subclass, enabled is not enough: what matters is removal from the tick registry.
                    bool ntAsleep = nt is DormantNetworkTransform dormantNt ? dormantNt.IsDormant : !nt.enabled;
                    if (!ntAsleep) { leakNt++; leaked = true; }
                }

                if (item.TryGetComponent(out Rigidbody body))
                {
                    if (!body.isKinematic) { nonKinematic++; leaked = true; }
                    if (body.collisionDetectionMode != CollisionDetectionMode.Discrete) { notDiscrete++; leaked = true; }
                }

                foreach (Collider collider in item.GetComponentsInChildren<Collider>(true))
                    if (collider.enabled) { collidersOn++; break; }

                if (leaked && offenders.Count < _offendersToList) offenders.Add(item.name);
            }

            var report = new StringBuilder();
            report.AppendLine($"[WorldItemDormancyProbe] role: {DescribeRole()}");
            report.AppendLine($"  Items in scene           : {items.Length}");
            report.AppendLine($"  Network-spawned          : {spawned}  (the rest weren't shown by the server, which is normal)");
            report.AppendLine($"  Dormant                  : {dormant}");
            report.AppendLine($"  Live (held/flying/car)   : {live}  <- only these may tick");
            report.AppendLine("  -- per-frame work leaks on DORMANT items (all must be 0) --");
            report.AppendLine($"    HeldItemBase.enabled        : {leakBase}");
            report.AppendLine($"    HeldItemClipDetector.enabled: {leakClip}");
            report.AppendLine($"    TrainRelativeSync.enabled   : {leakTrainSync}");
            report.AppendLine($"    NetworkRigidbody.enabled    : {leakNetRigidbody}");
            report.AppendLine($"    NetworkTransform not asleep : {leakNt}");
            report.AppendLine($"    Rigidbody not kinematic     : {nonKinematic}");
            report.AppendLine($"    Rigidbody not Discrete      : {notDiscrete}");
            report.AppendLine($"  Dormant with colliders enabled: {collidersOn}  (expected: only those near a player)");
            report.AppendLine("  -- NGO per-frame collections (all of its transform work) --");
            report.AppendLine($"    NetworkTransform static tick registry   : {CountStaticTickRegistrations()}");
            report.AppendLine($"    NetworkManager.NetworkTransformUpdate   : {CountManagerDictionary("NetworkTransformUpdate")}");
            report.AppendLine($"    NetworkManager.NetworkTransformFixedUpdate: {CountManagerDictionary("NetworkTransformFixedUpdate")}");

            if (offenders.Count > 0)
                report.AppendLine($"  Offenders: {string.Join(", ", offenders)}");

            if (leakBase + leakClip + leakTrainSync + leakNetRigidbody + leakNt + nonKinematic + notDiscrete > 0)
                Debug.LogError(report.ToString());
            else
                Debug.Log(report.ToString());
        }

        private static string DescribeRole()
        {
            NetworkManager manager = NetworkManager.Singleton;
            if (manager == null) return "no NetworkManager";
            if (manager.IsHost) return "HOST";
            if (manager.IsServer) return "dedicated server";
            if (manager.IsClient) return "CLIENT";
            return "not connected";
        }

        // Both counters below read package internals via reflection; diagnostics only, -1 means unknown.

        private static int CountStaticTickRegistrations()
        {
            try
            {
                FieldInfo field = typeof(NetworkTransform).GetField(
                    "s_NetworkTickRegistration", BindingFlags.Static | BindingFlags.NonPublic);
                if (field?.GetValue(null) is not System.Collections.IDictionary registrations) return -1;

                int total = 0;
                foreach (System.Collections.DictionaryEntry entry in registrations)
                {
                    FieldInfo setField = entry.Value.GetType().GetField(
                        "NetworkTransforms", BindingFlags.Instance | BindingFlags.Public);
                    if (setField?.GetValue(entry.Value) is System.Collections.ICollection set) total += set.Count;
                }

                return total;
            }
            catch (System.Exception) { return -1; }
        }

        private static int CountManagerDictionary(string fieldName)
        {
            try
            {
                NetworkManager manager = NetworkManager.Singleton;
                if (manager == null) return -1;

                FieldInfo field = typeof(NetworkManager).GetField(
                    fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
                return field?.GetValue(manager) is System.Collections.ICollection collection ? collection.Count : -1;
            }
            catch (System.Exception) { return -1; }
        }
    }
}
