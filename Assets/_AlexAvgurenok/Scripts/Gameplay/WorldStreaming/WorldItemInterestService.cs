using Avgurenok.API;
using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Server-side interest management for world items. Fixes Max Packet Queue Size overflow when a
    /// client connects: NGO must send every scene NetworkObject's full state (~1913 items, each with a
    /// NetworkTransform and 13 NetworkVariables), hundreds of KB in one scene sync event.
    ///
    /// Item prefabs have <c>NetworkObject.SpawnWithObservers</c> off, so items are excluded from scene
    /// sync (SceneEventData.SerializeScenePlacedObjects filters by <c>Observers.Contains(TargetClientId)</c>).
    /// This service then shows each client only nearby items via <c>NetworkShow</c>/<c>NetworkHide</c>,
    /// throttled per frame; without throttling the burst just moves to when a player enters a new area.
    ///
    /// Safe for in-scene objects: NetworkHide sends <c>DestroyGameObject = !InScenePlaced</c>, so the
    /// client's GameObject survives and can be shown again.
    ///
    /// The show radius (150 m) must stay larger than view distance (~115 m by fog/far plane), or players
    /// will see items they cannot pick up. Server only; on clients this component idles.
    /// </summary>
    [DefaultExecutionOrder(-300)]
    [DisallowMultipleComponent]
    public class WorldItemInterestService : MonoBehaviour, IRuntimable
    {
        [Header("Enable")]
        [Tooltip("Disable to return to the old everyone-sees-everything behavior. Then also restore " +
                 "SpawnWithObservers on the prefabs (migration step 5 with the enable flag), " +
                 "or items will show for no one.")]
        [SerializeField] private bool _enabled = true;

        [Header("Radii")]
        [Tooltip("Items closer than this (m) are shown to the client. Keep it LARGER than view distance " +
                 "(~115 m by fog), or the player will see items that can't be picked up.")]
        [SerializeField, Min(20f)] private float _showRadius = 150f;

        [Tooltip("How much farther an item hides again. Hysteresis: show/hide at the boundary " +
                 "are network messages, not a free flag toggle.")]
        [SerializeField, Min(10f)] private float _hideMargin = 50f;

        [Header("Budget")]
        [Tooltip("Max visibility changes (show OR hide) per frame, TOTAL across all clients. " +
                 "This is the main guard against the packet queue overflow recurring.")]
        [SerializeField, Min(4)] private int _maxVisibilityChangesPerFrame = 40;

        [Tooltip("How often to recompute visibility (s). Distances change slowly; " +
                 "more often is wasted work.")]
        [SerializeField, Min(0.1f)] private float _refreshInterval = 0.5f;

        [Header("Debug")]
        [SerializeField] private bool _logStats;

        private readonly List<HeldItemBase> _items = new();
        private readonly List<NetworkObject> _itemObjects = new();

        // Pending item+client visibility changes, drained by the per-frame budget.
        private readonly Queue<VisibilityChange> _pending = new();

        // Per-Refresh snapshot of client positions; see CollectClientPositions.
        private readonly List<ulong> _clientIds = new();
        private readonly List<Vector3> _clientPositions = new();

        private float _refreshTimer;
        private float _statsTimer;
        private int _changesThisSecond;

        private readonly Lazy<IRuntimeRegistry> _runtimeRegistry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private readonly struct VisibilityChange
        {
            public readonly int ItemIndex;
            public readonly ulong ClientId;
            public readonly bool Show;

            public VisibilityChange(int itemIndex, ulong clientId, bool show)
            {
                ItemIndex = itemIndex;
                ClientId = clientId;
                Show = show;
            }
        }

        private static bool IsServer =>
            NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer;

        private void Awake() => _runtimeRegistry.Value.Register(this);

        private void OnDestroy()
        {
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry))
                registry.Unregister(this);
        }

        /// <summary>
        /// Items register themselves on server spawn. Not FindObjectsByType: the scene has 30,000 prefab
        /// instances, and a scan would cost seconds on exactly the load we are trying to lighten.
        /// </summary>
        public void Register(HeldItemBase item)
        {
            if (item == null || !IsServer) return;
            if (!item.TryGetComponent(out NetworkObject netObj)) return;
            if (_items.Contains(item)) return;

            _items.Add(item);
            _itemObjects.Add(netObj);
        }

        public void Unregister(HeldItemBase item)
        {
            if (item == null) return;

            int index = _items.IndexOf(item);
            if (index < 0) return;

            _items.RemoveAt(index);
            _itemObjects.RemoveAt(index);

            // Queued indices shifted; drop the queue rather than show the wrong item. Next Refresh rebuilds it.
            _pending.Clear();
        }

        private void Update()
        {
            if (!_enabled || !IsServer) return;

            DrainPending();

            _refreshTimer -= Time.deltaTime;
            if (_refreshTimer <= 0f)
            {
                _refreshTimer = _refreshInterval;
                Refresh();
            }

            if (_logStats) TickStats();
        }

        /// <summary>
        /// Recomputes who should see what and enqueues only the difference; the per-frame budget applies it.
        /// No spatial index on purpose: ~6000 squared-distance checks twice a second are microseconds; the
        /// network messages are the real cost.
        /// </summary>
        private void Refresh()
        {
            if (_pending.Count > 0) return; // Previous batch not drained yet; don't pile up.

            NetworkManager manager = NetworkManager.Singleton;
            if (manager == null) return;

            float showSqr = _showRadius * _showRadius;
            float hideSqr = (_showRadius + _hideMargin) * (_showRadius + _hideMargin);

            CollectClientPositions(manager);
            if (_clientPositions.Count == 0) return;

            for (int i = 0; i < _items.Count; i++)
            {
                NetworkObject netObj = _itemObjects[i];
                if (netObj == null || !netObj.IsSpawned) continue;

                Vector3 itemPosition = netObj.transform.position;

                for (int c = 0; c < _clientPositions.Count; c++)
                {
                    ulong clientId = _clientIds[c];
                    float sqrDistance = (_clientPositions[c] - itemPosition).sqrMagnitude;
                    bool visible = netObj.IsNetworkVisibleTo(clientId);

                    // Hysteresis: show within showSqr, hide only beyond hideSqr.
                    if (!visible && sqrDistance <= showSqr) _pending.Enqueue(new VisibilityChange(i, clientId, true));
                    else if (visible && sqrDistance > hideSqr && !IsCarriedBy(i, clientId))
                        _pending.Enqueue(new VisibilityChange(i, clientId, false));
                }
            }
        }

        /// <summary>
        /// Gathers player positions once per pass, not per item. Clients without a spawned player (still
        /// loading) are skipped, since sending them state would recreate the queue overflow.
        ///
        /// The host is skipped too: its visibility is permanent. With SpawnWithObservers off the server is
        /// not an observer by default and ChangeOwnership to the host would silently fail, so
        /// HeldItemBase.EnsureServerIsObserver adds it once at item spawn.
        /// </summary>
        private void CollectClientPositions(NetworkManager manager)
        {
            _clientIds.Clear();
            _clientPositions.Clear();

            foreach (KeyValuePair<ulong, NetworkClient> pair in manager.ConnectedClients)
            {
                if (pair.Key == NetworkManager.ServerClientId) continue;

                NetworkObject playerObject = pair.Value?.PlayerObject;
                if (playerObject == null || !playerObject.IsSpawned) continue;

                _clientIds.Add(pair.Key);
                _clientPositions.Add(playerObject.transform.position);
            }
        }

        /// <summary>
        /// Spends the per-frame budget. Intent is re-checked on dequeue since frames pass between enqueue
        /// and processing and the player may have turned around.
        /// </summary>
        private void DrainPending()
        {
            int budget = _maxVisibilityChangesPerFrame;

            while (budget > 0 && _pending.Count > 0)
            {
                VisibilityChange change = _pending.Dequeue();
                if (change.ItemIndex >= _itemObjects.Count) continue;

                NetworkObject netObj = _itemObjects[change.ItemIndex];
                if (netObj == null || !netObj.IsSpawned) continue;
                if (netObj.IsNetworkVisibleTo(change.ClientId) == change.Show) continue;
                if (!change.Show && IsCarriedBy(change.ItemIndex, change.ClientId)) continue; // picked up since enqueue

                if (change.Show) netObj.NetworkShow(change.ClientId);
                else netObj.NetworkHide(change.ClientId);

                _changesThisSecond++;
                budget--;
            }
        }

        /// <summary>
        /// Never hide an item from the player carrying it (hand, pocket). On a teleport the server sees the player's
        /// new position before the item's (its held pose arrives separately and is smoothed), so the item looks far
        /// away; NetworkHide would then despawn it out of the owner's hand.
        /// </summary>
        private bool IsCarriedBy(int itemIndex, ulong clientId)
        {
            HeldItemBase item = _items[itemIndex];
            return item != null && item.IsHeld.Value && _itemObjects[itemIndex].OwnerClientId == clientId;
        }

        private void TickStats()
        {
            _statsTimer += Time.deltaTime;
            if (_statsTimer < 1f) return;
            _statsTimer = 0f;

            Debug.Log($"[WorldItemInterestService] managed items {_items.Count}, " +
                      $"visibility changes per second {_changesThisSecond}, queued {_pending.Count}");
            _changesThisSecond = 0;
        }
    }
}
