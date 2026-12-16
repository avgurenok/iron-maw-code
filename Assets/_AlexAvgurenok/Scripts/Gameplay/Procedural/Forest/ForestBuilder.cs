using System;
using System.Collections;
using System.Collections.Generic;
using Avgurenok.API;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using static Avgurenok.Gameplay.ForestPiece;

namespace Avgurenok.Gameplay
{
    /// <summary>What one leg's forest needs from the railroad. All positions are route space (XZ).</summary>
    public sealed class ForestLegRequest
    {
        public int LegIndex;
        public RNGManager Rng;
        public TrackField Track;
        /// <summary>Flat land top test (no bank, no ice).</summary>
        public Func<Vector2, bool> IsLand;
        /// <summary>Land cells of the leg rows: (x, y) grid cells, each TileSize square.</summary>
        public List<Vector2Int> Cells;
        public float TileSize;
        /// <summary>Route Z of station centers and half depths near this leg; nothing grows across their facade lines.</summary>
        public List<Vector2> StationBands;
        /// <summary>Signed offset of the power line from the track; NaN = no line.</summary>
        public float PowerLineOffset = float.NaN;
        /// <summary>Authored pickups (x, z, radius): nothing but grass grows inside, so they are never blocked or hidden.</summary>
        public List<Vector3> ClearZones = new();
        /// <summary>Track blockages (x, z, radius): landmarks keep their trail start away from them.</summary>
        public List<Vector3> BlockedTrack = new();
        /// <summary>Landmark footprints (x, z, radius): only grass inside, no big trees for GladeMargin past the rim.</summary>
        public List<Vector3> Glades = new();
        public float GladeMargin;
        /// <summary>Frost fields (x, z, radius): bare ice, nothing grows inside.</summary>
        public List<Vector3> IceFields = new();
        /// <summary>Leg progress 0..1 of the track tile nearest a route-space point (leg pacing); null = unknown.</summary>
        public Func<Vector2, float> LegProgressAt;
        /// <summary>Difficulty by leg number (null = none): risky loot, frost fields, landmark distance and count.</summary>
        public RouteDifficultySO Difficulty;
    }

    /// <summary>
    /// Forest of one leg. The land is cut into PatchSize squares; each patch picks a recipe by its distance band
    /// (mid / deep) on its own RNG stream (per grid patch, so a patch never depends on its neighbours), may get a quiet
    /// oddity or, deep in, become an anomaly. The hook band gets the Trackside overlay. Every emitted object is then
    /// filtered: land only, clear of the train, the power line cut, station facades and the hill.
    /// </summary>
    [NoAutoStaticsCleanup] // immutable recipe tables, stateless recipes
    public static class ForestBuilder
    {
        public const string RootName = "Forest";
        private const string StreamPrefix = "Forest.";
        private const int MaxReach = 3;
        // Far band: share of grass / small bushes kept (nobody walks there for undergrowth; saves objects).
        private const float FarUndergrowthKeep = 0.3f;
        /// <summary>Share of a clear zone's radius that grass also keeps off (the pickup itself stays visible).</summary>
        private const float ClearZoneGrassShare = 0.4f;

        private static readonly IForestRecipe TracksideRecipe = new Trackside();
        private static readonly (IForestRecipe recipe, float mid, float deep)[] Recipes =
        {
            (new SpruceForest(), 3f, 3f),
            (new MixedForest(), 3f, 2f),
            (new BirchGrove(), 1.5f, 1f),
            (new TallStand(), 0.5f, 2f),
            (new Thicket(), 1.5f, 1f),
            (new Glade(), 1.5f, 0.7f),
            (new Windfall(), 0.6f, 0.8f),
            (new RockyStand(), 0.5f, 0.6f),
        };
        private static readonly IForestRecipe[] Anomalies =
        {
            new PlantedRows(), new SquareGlade(), new TreeRing(), new Avenue(), new MiniatureGrove(), new GiantTree(),
            new RepeatedQuarter(), new MirroredForest(), new FencedStump(), new RockLine(), new SpiralGrove(),
            new Checkerboard(), new Palisade(), new ScaleGradient(), new LogStar(), new StumpPlantation(),
        };
        // Edge of the map: openly impossible.
        private static readonly IForestRecipe[] FarAnomalies =
        {
            new InvertedGrove(), new FloatingForest(), new SunkenForest(), new FallenForest(), new GiantMeadow(),
            new FrozenFall(), new StackedTrees(),
        };
        private static readonly IForestOddity[] Oddities =
        {
            new TwinTrees(), new SameYaw(), new CloneTrees(), new LeanTowardTrack(), new FenceToNowhere(),
            new NeatPlanks(), new StumpRing(), new BareCircle(), new SortedByHeight(),
            new TreeTriplet(), new MidFall(), new FloatingLog(), new SunkenTree(), new GiantPebble(), new Cairn(),
            new LogStarSmall(), new ExactLine(),
        };

        /// <summary>Only the server spawns leg loot; a connected pure client skips the roll (own RNG streams).</summary>
        public static bool RollsLootHere
        {
            get
            {
                // A leg may build before the host starts listening: roll unless this is a connected pure client.
                Unity.Netcode.NetworkManager net = Unity.Netcode.NetworkManager.Singleton;
                return !Application.isPlaying || net == null || !net.IsListening || net.IsServer;
            }
        }

        public static IEnumerator BuildLeg(ForestKitSO kit, Transform parent, ForestLegRequest request, StreamingBudget budget)
        {
            ChunkScatterLayer root = ChunkScatterLayer.Create(parent, RootName);

            ForestZones zones = kit.Zones;
            int perSide = Mathf.Max(1, Mathf.RoundToInt(request.TileSize / zones.PatchSize));
            float patchSize = request.TileSize / perSide;
            // The land strip is at most a few tiles wide (CoastSettings.MaxLeftTiles), so 3 tiles of search is enough.
            int reach = Mathf.Min(Mathf.CeilToInt((zones.MaxDistance + patchSize) / request.TileSize), MaxReach);

            Hill hill = PlanHill(kit, request);
            if (hill.Scale > 0f) Spawn(kit, root, new ForestPlacement { Piece = Mountain, Variant = hill.Variant, Position = hill.Center, Yaw = hill.Yaw, Scale = hill.Scale });

            var patch = new ForestPatch();
            var kept = new List<ForestPlacement>();
            int spawned = 0, anomalies = 0, oddities = 0;
            // Only the server spawns field loot: clients skip the roll (own RNG streams, the forest is unaffected).
            FieldLootSO lootKit = RollsLootHere && kit.FieldLoot != null && request.LegIndex >= kit.FieldLoot.FirstLeg ? kit.FieldLoot : null;
            LegFieldLoot loot = null;
            if (lootKit != null)
            {
                loot = root.gameObject.AddComponent<LegFieldLoot>();
                loot.Init(request.LegIndex);
            }
            budget.BeginFrame();
            foreach (Vector2Int cell in request.Cells)
            {
                Vector2 cellMin = new((cell.x - 0.5f) * request.TileSize, cell.y * request.TileSize);
                for (int py = 0; py < perSide; py++)
                for (int px = 0; px < perSide; px++)
                {
                    Vector2 min = cellMin + new Vector2(px * patchSize, py * patchSize);
                    Vector2 center = min + Vector2.one * (patchSize * 0.5f);
                    if (!request.Track.TryNearest(center, reach, out TrackHit hit)) continue;
                    if (hit.Distance > zones.MaxDistance + patchSize * 0.71f) continue;

                    DeterministicRNG rng = request.Rng.GetStream($"{StreamPrefix}{cell.x}.{cell.y}.{px}.{py}");
                    patch.Reset(kit, rng, min, patchSize, hit);
                    int strangeBefore = anomalies + oddities;
                    FillPatch(kit, patch, hit.Distance, ref anomalies, ref oddities);
                    bool strange = anomalies + oddities > strangeBefore;

                    kept.Clear();
                    foreach (ForestPlacement item in patch.Items)
                        if (patch.Contains(item.Position) && Filter(kit, request, hill, item, out ForestPlacement final)) kept.Add(final);
                    foreach (ForestPlacement item in kept)
                        if (Spawn(kit, root, item)) spawned++;
                    if (loot != null)
                        FieldLootRoller.RollPatch(kit, lootKit, request, request.Rng.GetStream($"ForestLoot.{cell.x}.{cell.y}.{px}.{py}"),
                                                  min, patchSize, strange, kept, hill.Scale > 0f ? new Vector3(hill.Center.x, hill.Center.y, hill.Clear) : Vector3.zero,
                                                  root.transform, loot, request.Rng.GetStream($"ForestLootBonus.{cell.x}.{cell.y}.{px}.{py}"));
                    if (budget.Exhausted) { yield return null; budget.BeginFrame(); }
                }
            }
            Debug.Log($"[{nameof(ForestBuilder)}] 🌲 Leg {request.LegIndex}: {spawned} objects in {root.CellCount} cells, {anomalies} anomalies, {oddities} oddities" +
                      (hill.Scale > 0f ? ", 1 hill" : "") + (loot != null ? $", {loot.Items.Count} field loot." : "."), root);
            if (loot != null) loot.MarkReady();
        }

        /// <summary>Recipe by band + overlay + strangeness. Returns a short label for object names (debug).</summary>
        private static string FillPatch(ForestKitSO kit, ForestPatch patch, float distance, ref int anomalies, ref int oddities)
        {
            ForestZones zones = kit.Zones;
            ForestStrangeness odd = kit.Strangeness;
            bool deep = distance >= zones.MidEnd;
            bool far = distance >= zones.FarFrom;
            DeterministicRNG rng = patch.Rng;
            string label;

            if (deep && rng.NextFloat() < (far ? odd.AnomalyFar : odd.AnomalyDeep))
            {
                IForestRecipe anomaly = far && rng.NextBool()
                    ? FarAnomalies[rng.Range(0, FarAnomalies.Length)]
                    : Anomalies[rng.Range(0, Anomalies.Length)];
                anomaly.Emit(patch);
                anomalies++;
                return "A_" + anomaly.Name;
            }

            float total = 0f;
            foreach (var r in Recipes) total += deep ? r.deep : r.mid;
            float pick = rng.NextFloat() * total;
            IForestRecipe recipe = Recipes[^1].recipe;
            foreach (var r in Recipes)
            {
                pick -= deep ? r.deep : r.mid;
                if (pick < 0f) { recipe = r.recipe; break; }
            }
            recipe.Emit(patch);
            label = recipe.Name;

            float oddChance = distance < zones.NearEnd + patch.Size * 0.5f ? odd.OddityNear : deep ? odd.OddityDeep : odd.OddityMid;
            if (rng.NextFloat() < oddChance)
            {
                IForestOddity oddity = Oddities[rng.Range(0, Oddities.Length)];
                oddity.Apply(patch);
                oddities++;
                label += "+" + oddity.Name;
            }

            // The hook band overlay; its own trees are filtered to the near band below.
            if (distance - patch.Size * 0.71f < zones.NearEnd) TracksideRecipe.Emit(patch);
            return label;
        }

        /// <summary>Land, train clearance, hook band, power line cut, stations and hill. May swap the piece.</summary>
        private static bool Filter(ForestKitSO kit, ForestLegRequest request, Hill hill, ForestPlacement item, out ForestPlacement result)
        {
            result = item;
            ForestZones zones = kit.Zones;
            if (!request.Track.TryNearest(item.Position, MaxReach, out TrackHit hit)) return false;
            if (hit.Distance > zones.MaxDistance) return false;
            if (hit.Distance > zones.FarFrom && item.Piece is Grass or Bush && Hash01(item.Position, 73) > FarUndergrowthKeep) return false;
            if (!request.IsLand(item.Position)) return false;
            foreach (Vector2 band in request.StationBands)
                if (Mathf.Abs(item.Position.y - band.x) < band.y + zones.FacadeMargin) return false;
            if (hill.Scale > 0f && (item.Position - hill.Center).sqrMagnitude < hill.Clear * hill.Clear) return false;

            bool tree = ForestPatch.IsTree(item.Piece);
            float d = hit.Distance;
            // Lake side land (rare jog fills): grass and low bushes only.
            if (hit.Signed < 0f && item.Piece is not (Grass or Bush)) return false;

            // Hook band: forest thins out, only young trees, rarely.
            if (d < zones.NearEnd && tree)
            {
                if (item.Piece is Spruce or TallSpruce) result.Piece = YoungSpruce;
                else if (item.Piece is Birch) result.Piece = YoungBirch;
                if (item.Piece != result.Piece) result.Variant = HashVariant(kit, result.Piece, item.Position);
                if (Hash01(item.Position, 17) > 0.25f) return false;
            }
            // Forest edge: trees thin from the near band over 20 m.
            else if (tree && Hash01(item.Position, 31) > Mathf.InverseLerp(zones.NearEnd - 2f, zones.NearEnd + 20f, d)) return false;

            // Power line cut: no trees; scrub and the stumps of what was cut.
            if (!float.IsNaN(request.PowerLineOffset) && Mathf.Abs(hit.Signed - request.PowerLineOffset) < zones.PowerLineClearing)
            {
                if (tree || item.Piece is BushTall or Rock or Log or Debris)
                {
                    float h = Hash01(item.Position, 47);
                    if (h < 0.3f) result.Piece = Bush;
                    else if (h < 0.55f) result.Piece = Grass;
                    else if (h < 0.6f) result.Piece = Stump;
                    else return false;
                    result.Variant = HashVariant(kit, result.Piece, item.Position);
                    result.Scale = Mathf.Min(result.Scale, 1f);
                    result.Lean = 0f;
                    result.Lift = 0f;
                }
            }

            ForestPrefab[] prefabs = kit.Get(result.Piece);
            if (prefabs.Length == 0) return false;
            float radius = prefabs[Mathf.Min(result.Variant, prefabs.Length - 1)].Radius * result.Scale;
            // Authored pickups: no stump, rock, tree or fence reaches into the zone; grass only keeps off the middle.
            foreach (Vector3 zone in request.ClearZones)
            {
                float reach = result.Piece is Grass ? zone.z * ClearZoneGrassShare : zone.z + radius;
                if ((item.Position - new Vector2(zone.x, zone.y)).sqrMagnitude < reach * reach) return false;
            }
            foreach (Vector3 ice in request.IceFields)
            {
                float reach = ice.z + (result.Piece is Grass ? -0.5f : radius);
                if ((item.Position - new Vector2(ice.x, ice.y)).sqrMagnitude < reach * reach) return false;
            }
            foreach (Vector3 glade in request.Glades)
            {
                float d2 = (item.Position - new Vector2(glade.x, glade.y)).sqrMagnitude;
                float rim = glade.z + radius;
                if (d2 < rim * rim && result.Piece is not Grass) return false;
                float edge = glade.z + request.GladeMargin + radius;
                if (d2 < edge * edge && result.Piece is Spruce or TallSpruce or Birch) return false;
            }
            float clearance = result.Piece switch
            {
                Grass => zones.GrassFrom,
                Spruce or YoungSpruce or TallSpruce or Birch or YoungBirch => zones.TreeClearance + radius,
                _ => zones.PropClearance + radius,
            };
            return d >= clearance;
        }

        private struct Hill
        {
            public Vector2 Center;
            public float Scale, Yaw, Clear;
            public int Variant;
        }

        /// <summary>Maybe one snow hill per leg, deep on the land side, where nothing from the train can see it.</summary>
        private static Hill PlanHill(ForestKitSO kit, ForestLegRequest request)
        {
            ForestStrangeness s = kit.Strangeness;
            ForestPrefab[] hills = kit.Get(Mountain);
            DeterministicRNG rng = request.Rng.GetStream($"{StreamPrefix}Hill.{request.LegIndex}");
            if (hills.Length == 0 || request.Cells.Count == 0 || rng.NextFloat() >= s.MountainPerLeg) return default;

            for (int attempt = 0; attempt < 12; attempt++)
            {
                Vector2Int cell = request.Cells[rng.Range(0, request.Cells.Count)];
                var p = new Vector2((cell.x + rng.Range(-0.5f, 0.5f)) * request.TileSize, (cell.y + rng.Range(0f, 1f)) * request.TileSize);
                if (!request.Track.TryNearest(p, 2, out TrackHit hit) || hit.Signed <= 0f) continue;
                // Push it out to the wanted distance from the track, on the land side.
                Vector2 away = -hit.TowardTrack;
                Vector2 center = p + away * (rng.Range(s.MountainDistance.x, s.MountainDistance.y) - hit.Distance);
                if (!request.IsLand(center)) continue;
                if (!request.Track.TryNearest(center, 2, out TrackHit check) || check.Signed < s.MountainDistance.x - 5f) continue;

                int variant = rng.Range(0, hills.Length);
                float scale = rng.Range(s.MountainScale.x, s.MountainScale.y);
                return new Hill
                {
                    Center = center, Variant = variant, Scale = scale, Yaw = rng.Range(0f, 360f),
                    Clear = hills[variant].Radius * scale * 0.85f,
                };
            }
            return default;
        }

        /// <summary>Data only: the layer draws it instanced and clones its colliders near anchors.</summary>
        private static bool Spawn(ForestKitSO kit, ChunkScatterLayer root, ForestPlacement item)
        {
            ForestPrefab[] prefabs = kit.Get(item.Piece);
            ForestPrefab prefab = prefabs[Mathf.Min(item.Variant, prefabs.Length - 1)];
            if (prefab.Prefab == null) return false;
            return root.Add(prefab.Prefab, new Vector3(item.Position.x, item.Lift, item.Position.y), item.Rotation,
                            prefab.Prefab.transform.localScale * item.Scale);
        }

        /// <summary>Stable 0..1 from a position: filter decisions never consume the patch RNG.</summary>
        private static float Hash01(Vector2 p, int salt)
        {
            ulong h = DeterministicRNG.Derive((ulong)(uint)Mathf.RoundToInt(p.x * 100f) << 32 | (uint)Mathf.RoundToInt(p.y * 100f), (ulong)salt);
            return (h >> 40) / (float)(1UL << 24);
        }

        private static int HashVariant(ForestKitSO kit, ForestPiece piece, Vector2 p) =>
            Mathf.Min(Mathf.FloorToInt(Hash01(p, 61) * kit.Get(piece).Length), Mathf.Max(0, kit.Get(piece).Length - 1));
    }
}
