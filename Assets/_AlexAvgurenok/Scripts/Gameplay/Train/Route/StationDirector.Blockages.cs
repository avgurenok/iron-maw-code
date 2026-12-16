using System.Collections.Generic;
using System.Text;
using Unity.Scripting.LifecycleManagement;
using Avgurenok.API;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Track blockages (TrackBlockageSO through the leg rules). Server: spawns the planned blockages of every built leg
    /// ahead (RailroadGenerator.GetLegBlockages), despawns them with the released world, and on a leg brakes the train
    /// in front of the nearest standing one: the station autopilot takes over just early enough to stop with clearance,
    /// the lever is forced to STOP and locked with its own reason until the blockage is cleared. Cheats spawn extra
    /// blockages ahead and never let the train run through one (rush is braked like any train, warp stops short).
    /// </summary>
    public partial class StationDirector
    {
        private readonly Dictionary<(int Leg, int Index), TrackBlockage> _blockages = new();
        private readonly List<(int Leg, int Index)> _blockageScratch = new();
        private TrackBlockage _heldBy; // Server: the blockage the train is stopping or stopped at.
        private float _heldCruise;
        private int _cheatBlockageIndex = 1000;

        /// <summary>Server: the train is braking for, or standing at, a blockage (RescueCoalDrop waits meanwhile).</summary>
        public bool Server_IsHeldByBlockage => _heldBy != null;

        /// <summary>Server: live blockages (tests, cheats).</summary>
        public IEnumerable<TrackBlockage> Server_Blockages
        {
            get
            {
                foreach (TrackBlockage b in _blockages.Values)
                    if (b != null && b.IsSpawned) yield return b;
            }
        }

        private TrackBlockageSO BlockageSettings => _legRules != null ? _legRules.Blockages : null;

        private void ServerTickBlockages(float offset)
        {
            ServerSyncBlockages();
            if (_phase.Value == StationPhase.Cruising) ServerHoldForBlockage(offset);
            else if (_heldBy != null) ServerReleaseBlockageHold(cleared: false);
        }

        /// <summary>Spawns planned blockages of built legs not yet released; despawns those of released legs.</summary>
        private void ServerSyncBlockages()
        {
            TrackBlockageSO settings = BlockageSettings;
            int released = _released.Value;

            _blockageScratch.Clear();
            foreach (KeyValuePair<(int Leg, int Index), TrackBlockage> pair in _blockages)
                if (pair.Key.Leg <= released) _blockageScratch.Add(pair.Key);
            foreach ((int Leg, int Index) key in _blockageScratch)
            {
                TrackBlockage gone = _blockages[key];
                if (gone != null && gone.IsSpawned) gone.NetworkObject.Despawn(true);
                _blockages.Remove(key);
            }

            if (settings == null) return;
            for (int leg = Mathf.Max(released + 1, settings.FirstLeg); leg <= _station.Value + 1; leg++)
            {
                LegBlockages planned = _world.GetLegBlockages(leg);
                if (planned == null) continue;
                for (int i = 0; i < planned.Count; i++)
                {
                    if (_blockages.ContainsKey((leg, i))) continue;
                    TrackBlockagePlan plan = planned.Plan(i);
                    _blockages[(leg, i)] = ServerSpawnBlockage(settings, leg, plan, planned.WorldPose(i));
                }
            }
        }

        private TrackBlockage ServerSpawnBlockage(TrackBlockageSO settings, int leg, TrackBlockagePlan plan, Pose pose)
        {
            TrackBlockage prefab = settings.PrefabFor(plan.Kind);
            if (prefab == null)
            {
                Debug.LogError($"[{nameof(StationDirector)}] {settings.name} has no {plan.Kind} prefab; run IRON MAW/Route/Rebuild Track Blockages.", settings);
                return null;
            }
            TrackBlockage blockage = Instantiate(prefab, pose.position, pose.rotation);
            RailroadGenerator world = _world;
            blockage.Server_Setup(leg, plan, settings.SoloSeconds(plan.Kind, leg, Difficulty), p => world == null || world.IsLandAt(p));
            try
            {
                blockage.NetworkObject.Spawn(destroyWithScene: true);
            }
            catch (System.Exception ex)
            {
                Destroy(blockage.gameObject);
                Debug.LogError($"[{nameof(StationDirector)}] Spawning the {plan.Kind} blockage of leg {leg} failed: {ex}", this);
                return null;
            }
            Debug.Log($"[{nameof(StationDirector)}] Leg {leg}: {plan.Kind} blockage at {plan.Progress:P0} " +
                      $"({blockage.Server_SoloSeconds:F0} s solo).", blockage);
            return blockage;
        }

        /// <summary>Root offset where the train stops in front of <paramref name="blockage"/>; NaN until the path knows it.</summary>
        private float BlockageStopRoot(TrackBlockage blockage)
        {
            if (float.IsNaN(blockage.Server_PathOffset))
            {
                if (!TryGetMarks(_station.Value + 1, out _)) return float.NaN; // leg path not committed yet
                blockage.Server_PathOffset = _train.Path.GetOffsetAtPosition(blockage.transform.position);
            }
            TrackBlockageSO settings = BlockageSettings;
            float clearance = settings != null ? settings.StopClearance : 3f;
            return blockage.Server_PathOffset - blockage.Server_FrontReach - clearance - _noseOffset;
        }

        /// <summary>Nearest standing blockage of this leg ahead of the train (its stop point not yet passed).</summary>
        private TrackBlockage NextBlockageAhead(float offset, out float stopRoot)
        {
            stopRoot = float.PositiveInfinity;
            TrackBlockage best = null;
            foreach (KeyValuePair<(int Leg, int Index), TrackBlockage> pair in _blockages)
            {
                TrackBlockage b = pair.Value;
                if (pair.Key.Leg != _station.Value || b == null || !b.IsSpawned || !b.IsBlocking) continue;
                float stop = BlockageStopRoot(b);
                if (float.IsNaN(stop) || stop < offset - 2f || stop >= stopRoot) continue;
                stopRoot = stop;
                best = b;
            }
            return best;
        }

        private void ServerHoldForBlockage(float offset)
        {
            TrackBlockageSO settings = BlockageSettings;
            float decel = settings != null ? settings.BrakeDecel : _decel;

            if (_heldBy != null)
            {
                if (!_heldBy.IsSpawned || !_heldBy.IsBlocking)
                {
                    ServerReleaseBlockageHold(cleared: true);
                    return;
                }
                _train.Server_SetAutopilot(_heldCruise, Mathf.Max(offset, BlockageStopRoot(_heldBy)), decel);
                return;
            }

            TrackBlockage next = NextBlockageAhead(offset, out float stopRoot);
            if (next == null) return;
            float v = _train.ServerSpeed;
            float brake = v * v / (2f * decel);
            float margin = settings != null ? settings.EngageMargin : 30f;
            if (stopRoot - offset > brake + margin) return;

            _heldBy = next;
            // Keep the speed it came with (the boiler no longer drives it); a train already at rest stays put.
            _heldCruise = v < 0.3f ? 0f : Mathf.Max(v, 2.5f);
            _train.Server_SetAutopilot(_heldCruise, Mathf.Max(offset, stopRoot), decel);
            if (_lever != null) _lever.Server_ForceNotch(ThrottleLever.StopNotch);
            ServerApplyLeverGate(ready: false);
            BlockageNoticeRpc((byte)next.Kind, cleared: false);
            Debug.Log($"[{nameof(StationDirector)}] Track blocked ({next.Kind}): braking from {v:F1} m/s, " +
                      $"{stopRoot - offset:F0} m to the stop.", next);
        }

        private void ServerReleaseBlockageHold(bool cleared)
        {
            TrackBlockage was = _heldBy;
            _heldBy = null;
            if (_phase.Value != StationPhase.Cruising) return; // arrival/departure own the autopilot and the lever
            _train.Server_ReleaseAutopilot();
            ServerApplyLeverGate(ready: false);
            if (cleared && was != null) BlockageNoticeRpc((byte)was.Kind, cleared: true);
        }

        [Rpc(SendTo.Everyone)]
        private void BlockageNoticeRpc(byte kind, bool cleared)
        {
            TrackBlockageSO settings = BlockageSettings;
            if (settings == null || !_registry.Value.TryGetFirst(out ContributorNotice line)) return;
            if (!LocalPlayerNearTrain(settings.NoticeRange)) return;
            // One unique notice per game: snow pile, wrecked Carrier, cleared. Spent only when actually shown.
            int key = cleared ? -1 : kind;
            if (!_blockageNoticesSeen.Add(key)) return;
            string text = cleared ? settings.ClearedNotice : settings.NoticeFor((TrackBlockageKind)kind);
            line.ShowAlarm(ContributorNoticeText(text), cleared ? settings.ClearedInk : settings.NoticeInk, settings.NoticeSeconds);
        }

        /// <summary>Notice keys (-1 = cleared, else TrackBlockageKind) already shown to the local player. Survives restarts.</summary>
        [NoAutoStaticsCleanup]
        private static readonly HashSet<int> _blockageNoticesSeen = new();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetBlockageNotices() => _blockageNoticesSeen.Clear();

        /// <summary>The local player is on the train or within <paramref name="range"/> m of it (Safe-zone proximity).</summary>
        private bool LocalPlayerNearTrain(float range)
        {
            foreach (PlayerComponentsContainer p in _registry.Value.GetAll<PlayerComponentsContainer>())
                if (p != null && p.IsSpawned && p.IsOwner && p.IsLocalPlayer)
                    return p.TrainProximity != null && p.TrainProximity.DistanceMeters <= range;
            return false;
        }

        private static string ContributorNoticeText(string english)
        {
            string[] lines = english.Split('\n');
            for (int i = 0; i < lines.Length; i++) lines[i] = Loc.T(lines[i]);
            return string.Join("\n", lines);
        }

        /// <summary>Warp cheat: never past the stop point of a standing blockage.</summary>
        private float ClampToBlockage(float target, float offset)
        {
            TrackBlockage next = NextBlockageAhead(offset, out float stopRoot);
            return next != null ? Mathf.Min(target, stopRoot) : target;
        }

        // ── Cheats ────────────────────────────────────────────────────────────

        /// <summary>Server cheat: a blockage of <paramref name="kind"/> on the track <paramref name="metersAhead"/> past the nose.</summary>
        public TrackBlockage Server_CheatSpawnBlockage(TrackBlockageKind kind, float metersAhead, out string reason)
        {
            reason = null;
            TrackBlockageSO settings = BlockageSettings;
            if (!IsServer || _phase.Value != StationPhase.Cruising || _train == null || _train.Path == null)
            {
                reason = "only while cruising on a leg.";
                return null;
            }
            if (settings == null)
            {
                reason = "no TrackBlockageSO on the leg rules.";
                return null;
            }
            float at = _train.ServerPathOffset + _noseOffset + Mathf.Max(20f, metersAhead);
            if (TryGetLegSpan(out _, out float end)) at = Mathf.Min(at, end);
            TrainPath path = _train.Path;
            Vector3 forward = path.GetRotation(at) * Vector3.forward;
            forward.y = 0f;
            var pose = new Pose(path.GetPosition(at), Quaternion.LookRotation(forward.sqrMagnitude > 0.0001f ? forward : Vector3.forward));
            var plan = new TrackBlockagePlan
            {
                Kind = kind,
                Variant = (byte)Random.Range(0, kind == TrackBlockageKind.SnowPile ? TrackBlockagePlanner.PileVariants : 2),
                Progress = _serverLegProgress,
                VisualYaw = kind == TrackBlockageKind.SnowPile ? Random.Range(0f, 360f) : Random.Range(-4f, 4f),
                Seed = (uint)Random.Range(1, int.MaxValue),
            };
            TrackBlockage blockage = ServerSpawnBlockage(settings, _station.Value, plan, pose);
            if (blockage != null) _blockages[(_station.Value, _cheatBlockageIndex++)] = blockage;
            else reason = "spawn failed (see the console).";
            return blockage;
        }

        /// <summary>Server cheat: clears every standing blockage (normal removal and loot).</summary>
        public int Server_CheatClearBlockages()
        {
            int cleared = 0;
            foreach (TrackBlockage b in Server_Blockages)
            {
                if (!b.IsBlocking) continue;
                b.Server_ClearNow();
                cleared++;
            }
            return cleared;
        }

        /// <summary>Server: one line per live blockage.</summary>
        public string Server_BlockageStatus()
        {
            var sb = new StringBuilder();
            float offset = _train != null ? _train.ServerPathOffset : 0f;
            foreach (KeyValuePair<(int Leg, int Index), TrackBlockage> pair in _blockages)
            {
                TrackBlockage b = pair.Value;
                if (b == null || !b.IsSpawned) continue;
                float stop = pair.Key.Leg == _station.Value && _train != null ? BlockageStopRoot(b) : float.NaN;
                sb.Append($"leg {pair.Key.Leg}#{pair.Key.Index} {b.Kind} {(b.IsBlocking ? "blocking" : "cleared")} " +
                          $"{b.Progress:P0} diggers {b.DiggerCount}+{b.Server_SimulatedDiggers} solo {b.Server_SoloSeconds:F0}s " +
                          $"stop in {stop - offset:F0} m{(b == _heldBy ? " HOLDING" : "")}\n");
            }
            return sb.Length > 0 ? sb.ToString().TrimEnd() : "no blockages";
        }
    }
}
