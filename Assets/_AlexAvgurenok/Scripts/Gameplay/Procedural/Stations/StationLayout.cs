using System;
using Unity.Scripting.LifecycleManagement;
using System.Collections.Generic;
using System.Linq;
using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    public enum StationKind : byte { Start, Intermediate }

    public enum StationRole : byte
    {
        HallEnd, Gate, Tunnel, TunnelRing, Hall, HallTruss, HallRib,
        FacadeRear, FacadeFront, FacadeCorner, Decor, Light,
        /// <summary>Station shop prop (pedestal, dispenser, free coal box); its category is in StationPlan.ShopCategories.</summary>
        Shop,
    }

    public enum StationGateSide : byte { None, Entry, Exit }

    /// <summary>
    /// Separately loaded station parts. A shell is what the outside sees: its facade line (endless), tunnels and gate.
    /// The interior (hall, decor, every light, side walls) exists only while the train is at the station.
    /// </summary>
    [Flags]
    public enum StationParts : byte
    {
        None = 0,
        EntryShell = 1,
        Interior = 2,
        ExitShell = 4,
        All = EntryShell | Interior | ExitShell,
    }

    /// <summary>Planar pose: position plus yaw. The whole kit is placed this way.</summary>
    public readonly struct StationPose
    {
        public readonly Vector3 Position;
        public readonly float Yaw;

        public StationPose(Vector3 position, float yaw)
        {
            Position = position;
            Yaw = yaw;
        }

        public StationPose(float x, float y, float z, float yaw = 0f) : this(new Vector3(x, y, z), yaw) { }

        public Quaternion Rotation => Quaternion.Euler(0f, Yaw, 0f);

        public Vector3 TransformPoint(Vector3 local) => Position + Rotation * local;

        public static StationPose operator *(StationPose parent, StationPose child)
            => new(parent.TransformPoint(child.Position), parent.Yaw + child.Yaw);

        public static StationPose At(StationSocket socket) => new(socket.Position, socket.Yaw);
    }

    public readonly struct StationPlacement
    {
        public readonly string Module;
        public readonly StationPose Pose;
        public readonly StationRole Role;
        public readonly int Bay;
        public readonly StationGateSide Gate;
        /// <summary>Its sockets get no decor (the wall behind the altar counter stays bare).</summary>
        public readonly bool NoDecor;

        public StationPlacement(string module, StationPose pose, StationRole role, int bay = -1, StationGateSide gate = StationGateSide.None, bool noDecor = false)
        {
            Module = module;
            Pose = pose;
            Role = role;
            Bay = bay;
            Gate = gate;
            NoDecor = noDecor;
        }
    }

    /// <summary>Station-wide style choices; changing them per bay would break at the seams.</summary>
    public sealed class StationStyle
    {
        public string Theme;
        public string Facade;
        public string Rib;
        public string Ring;
        public string TrackBed;
        public string Tunnel;
        public bool TrussAlong;
        public int TrussCross;
        public int Colonnade;
        public int Buttress;
        public int FacadeButtress;
        public int LightPhase;

        public override string ToString() =>
            $"theme={Theme} facade={Facade} rib={Rib} ring={Ring} trackbed={TrackBed} tunnel={Tunnel} " +
            $"trussAlong={TrussAlong} trussCross={TrussCross} colonnade={Colonnade} buttress={Buttress} " +
            $"facadeButtress={FacadeButtress} lightPhase={LightPhase}";
    }

    /// <summary>
    /// Finished station plan in local space: root is the track axis at the rear facade, +Z is travel direction.
    /// Nothing is instantiated here; StationBuilder does that.
    /// </summary>
    public sealed class StationPlan
    {
        public StationKind Kind;
        public int Bays;
        public int Tunnels;
        public int Tiers;
        public int FacadeSegmentsPerSide;
        public StationStyle Style;

        /// <summary>Block depth along the track, m (rear to front facade).</summary>
        public float Depth;
        public float Hall0;
        public float Hall1;
        /// <summary>Facade block half-width (X), m.</summary>
        public float FacadeHalfWidth;
        /// <summary>Facade height to the top, m.</summary>
        public float FacadeHeight;
        /// <summary>Entry gate door Z (NaN for the start station, which has no entry).</summary>
        public float EntryDoorZ = float.NaN;
        public float ExitDoorZ;

        /// <summary>First of the two hall bays the altar (Hall_PlatformAltar, 16 m) covers, -1 if the station is too short.</summary>
        public int AltarBay = -1;
        /// <summary>Pose of the Hall_PlatformAltar module; its Well / Counter sockets locate the mouth and the counter window.</summary>
        public StationPose AltarPose;

        /// <summary>Seed of this station's shop stock (ShopStock.Roll); same on every machine.</summary>
        public ulong ShopSeed;
        /// <summary>Seed of the color scheme (StationPaletteSO); 0 = keep the baked palette.</summary>
        public ulong ColorSeed;
        /// <summary>First and last hall bay of the crew shop (goods for the players); -1 when there is none.</summary>
        public int ShopFirstBay = -1;
        public int ShopLastBay = -1;
        /// <summary>First and last hall bay of the Carrier shop (installations for the locomotive); -1 when there is none.</summary>
        public int CarrierShopFirstBay = -1;
        public int CarrierShopLastBay = -1;
        /// <summary>Station (x, z) the zone's lamp hangs over: the centre of its stands' footprints; NaN when nothing stands there.</summary>
        public Vector2 ShopLampSpot = new(float.NaN, float.NaN);
        public Vector2 CarrierShopLampSpot = new(float.NaN, float.NaN);
        /// <summary>Shop rows run in reverse order along the track (layout variety only).</summary>
        public bool ShopMirrored;
        /// <summary>Items index -> what that shop prop sells. The free coal box is not in it.</summary>
        public readonly Dictionary<int, ShopCategory> ShopCategories = new();
        /// <summary>Items index of the free coal box, -1 if the station has none.</summary>
        public int CoalBoxItem = -1;
        /// <summary>Items index of the Route Advisory board (beside the coal box), -1 if there is none.</summary>
        public int AdvisoryBoardItem = -1;

        public readonly List<StationPlacement> Items = new();
        /// <summary>Spotlight poses (Light sockets), gates first so they get shadows if any are allowed.</summary>
        public readonly List<(StationPose Pose, StationLampKind Kind)> Lights = new();
        /// <summary>Narrow shadowless beams (Hall_AltarLamp Light sockets): the kit's Well lamp settings.</summary>
        public readonly List<StationPose> Beams = new();
        /// <summary>Beacon masts outside each tunnel portal (Rear = entry shell, else exit shell).</summary>
        public readonly List<(StationPose Pose, bool Rear)> Beacons = new();
    }

    /// <summary>
    /// Port of assemble() / decorate() / light_plan() from station_kit_v2.py, in Unity coordinates and on the
    /// project's deterministic RNG (all clients get the same station). Reference layout: StationKit_v2_layout_*.json;
    /// all non-random parts (hall, gates, tunnels, facades, sides) match it position for position.
    ///
    /// Difference from the .py: theme multipliers apply to full module names for vaults, walls and tunnels too
    /// (the script's "Hall_VaultPipes" keys never matched "Pipes", so the Machine theme added no pipes).
    /// </summary>
    [NoAutoStaticsCleanup]
    public static class StationLayout
    {
        public const float Bay = 8f;
        public const float Segment = 32f;
        public const float Tier = 32f;
        public const float TopHeight = 6f;
        public const float DoorZInGate = 4f;
        public const float DoorOpenDistance = 4.7f;
        public const float TunnelHalfWidth = 3.5f;
        /// <summary>
        /// Beacon mast (x, distance out from the face) per facade type, in facade-line space: left of the portal arch seen
        /// from outside (x < 0, clear of the outer arch band at 8.7), just past every ground-level accessory of that type
        /// (arch relief, fins, chute troughs, penstock thrust blocks). Pilaster stands at x -16, where its first facade
        /// inclined tower always is, and goes in front of that tower's foot (BeaconTowerFootReach). Measured with the 2.8 m mast footprint up to 18 m against the built colliders
        /// (AgentScripts/BeaconClearance.cs, same for every tier count) plus 0.4 m. Rerun after facade geometry changes.
        /// </summary>
        private static readonly Dictionary<string, Vector2> BeaconMounts = new()
        {
            ["Pilaster"] = new(-16f, 6.5f), ["Monolith"] = new(-11.5f, 3.5f), ["Fins"] = new(-11.5f, 5.0f),
            ["Ribbon"] = new(-11.5f, 3.5f), ["Penstock"] = new(-11.5f, 16.0f), ["Overhang"] = new(-11.5f, 3.5f),
            ["Chutes"] = new(-11.5f, 14.0f),
        };

        /// <summary>How far an inclined tower's ground foot reaches along its local +Z (outward from the facade), m. From the kit meshes.</summary>
        private static readonly Dictionary<string, float> BeaconTowerFootReach = new()
        {
            ["Exterior_InclinedTower64"] = 31.9f, ["Exterior_InclinedTower128"] = 61.7f,
        };
        /// <summary>Gap between a tower foot and the beacon plinth center (plinth half-size 1.3 + 0.7).</summary>
        private const float BeaconTowerGap = 2f;
        public const float VestibuleTop = 8.1f;
        public const float WallLeftX = -16.5f;
        /// <summary>Platform coping, station |x| (platform runs from the side wall to -PlatformEdgeX).</summary>
        public const float PlatformEdgeX = 3.6f;
        public const float WallRightX = 6.0f;
        /// <summary>How far the hall end walls (gate portal trim, dead-end slab) reach into the hall, m.</summary>
        public const float HallEndInset = 0.8f;
        public const int MaxLeaningTiers = 4;

        public static readonly string[] FacadeTypes = { "Pilaster", "Monolith", "Fins", "Ribbon", "Penstock", "Overhang", "Chutes" };
        /// <summary>Extra facade segments per side beyond the station ground, so the block reads as too wide to walk around.</summary>
        public const int ExtraFacadeSegments = 3;
        private static readonly string[] ThemeNames = { "Broadcast", "Concrete", "Empty", "Machine", "Waiting" };

        // null means place nothing; the Empty theme boosts it so the station thins out.
        private static readonly Dictionary<string, Dictionary<string, float>> Themes = new()
        {
            ["Waiting"] = new() { ["Decor_BenchRow"] = 2.0f, ["Decor_DepartureBoard"] = 2.5f, ["Decor_ClockGiant"] = 2.0f, ["Decor_QueueBarrier"] = 2.0f, ["Decor_CoatRail"] = 1.5f },
            ["Machine"] = new() { ["Decor_Boiler"] = 2.5f, ["Decor_FanGiant"] = 2.0f, ["Decor_PipeRiser"] = 2.5f, ["Decor_Loudspeakers"] = 1.5f, ["Hall_VaultPipes"] = 2.0f, ["Hall_VaultVent"] = 2.0f, ["Hall_WallLPipes"] = 2.0f, ["Tunnel_Pipes"] = 2.0f },
            ["Broadcast"] = new() { ["Decor_TVStack"] = 3.0f, ["Decor_Loudspeakers"] = 3.0f, ["Decor_ClockGiant"] = 1.5f },
            ["Concrete"] = new() { ["Decor_ConcreteBlocks"] = 2.0f, ["Decor_Monument"] = 3.0f, ["Decor_WallRelief"] = 3.0f, ["Decor_BenchRow"] = 1.5f },
            ["Empty"] = new() { [NoneKey] = 2.5f },
        };

        private const string NoneKey = "<none>";

        private static readonly Dictionary<string, (string Name, float Weight)[]> DecorRules = new()
        {
            ["Floor"] = new[] { ("Decor_BenchRow", 2.0f), ("Decor_Loudspeakers", 0.7f), ("Decor_DepartureBoard", 0.35f), ("Decor_ConcreteBlocks", 0.5f), ("Decor_Monument", 0.12f), ((string)null, 7f) },
            ["Edge"] = new[] { ("Decor_BenchRow", 1.0f), ((string)null, 5f) },
            ["Wall"] = new[] { ("Decor_Boiler", 0.6f), ("Decor_PipeRiser", 0.6f), ("Decor_TVStack", 0.3f), ("Decor_StairsToNowhere", 0.25f), ("Decor_CoatRail", 0.3f), ("Decor_QueueBarrier", 0.3f), ("Decor_BenchRow", 0.6f), ("Decor_ConcreteBlocks", 0.4f), ((string)null, 5f) },
            ["WallL"] = new[] { ("Decor_ClockGiant", 0.5f), ("Decor_FanGiant", 0.3f), ("Decor_WallRelief", 0.15f), ((string)null, 4f) },
            ["WallR"] = new[] { ("Decor_ClockGiant", 0.3f), ("Decor_FanGiant", 0.4f), ((string)null, 4f) },
            ["Fan"] = new[] { ("Decor_FanGiant", 1f) },
            ["NicheTunnel"] = new[] { ("Decor_Shrine", 0.5f), ((string)null, 1f) },
            ["BufferStop"] = new[] { ("Decor_BufferStop", 1f) },
            ["AbovePortal"] = new[] { ("Decor_ClockGiant", 0.6f), ((string)null, 1f) },
            ["Signal"] = new[] { ("Decor_Signal", 1f), ((string)null, 1f) },
        };

        private static readonly HashSet<string> UniquePerStation = new()
        {
            "Decor_DepartureBoard", "Decor_StairsToNowhere", "Decor_CoatRail", "Decor_QueueBarrier",
            "Decor_Monument", "Decor_WallRelief", "Decor_TVStack",
        };

        private static readonly Dictionary<string, int> MaxPerStation = new()
        {
            ["Decor_ClockGiant"] = 1, ["Decor_FanGiant"] = 2, ["Decor_Boiler"] = 2, ["Decor_PipeRiser"] = 4,
            ["Decor_Loudspeakers"] = 3, ["Decor_ConcreteBlocks"] = 3,
        };

        // Each feature prop gets its own ceiling light.
        private static readonly HashSet<string> Features = new()
        {
            "Decor_StairsToNowhere", "Decor_Monument", "Decor_TVStack", "Decor_QueueBarrier", "Decor_CoatRail",
            "Decor_DepartureBoard", "Decor_ClockGiant", "Decor_WallRelief",
        };

        /// <summary>Block depth along the track for a given composition, known before generation to fit the station in a tile.</summary>
        public static float DepthOf(StationKind kind, int bays, int tunnels)
            => kind == StationKind.Start ? Bay * (bays + tunnels + 3) : Bay * (bays + 2 * tunnels + 4);

        /// <summary>Which loadable part an item belongs to: facade lines and gates by role, the rest by position along the track.</summary>
        public static StationParts PartOf(StationPlacement item, StationPlan plan)
        {
            switch (item.Role)
            {
                case StationRole.FacadeRear: return StationParts.EntryShell;
                case StationRole.FacadeFront: return StationParts.ExitShell;
                case StationRole.FacadeCorner:
                case StationRole.Light: return StationParts.Interior;
                case StationRole.Gate: return item.Gate == StationGateSide.Entry ? StationParts.EntryShell : StationParts.ExitShell;
            }

            float z = item.Pose.Position.z;
            if (z < plan.Hall0 - 0.01f) return StationParts.EntryShell;
            if (z >= plan.Hall1 + Bay - 0.01f) return StationParts.ExitShell;
            return StationParts.Interior;
        }

        /// <summary>32 m segments per side needed to cover halfWidth, plus ExtraFacadeSegments.</summary>
        public static int SegmentsForHalfWidth(float halfWidth)
            => Mathf.Max(1, Mathf.CeilToInt((halfWidth - Segment * 0.5f) / Segment)) + ExtraFacadeSegments;

        /// <summary>Hall start and end along the track, known before generation (the train stop is computed from them).</summary>
        public static (float Hall0, float Hall1) HallSpan(StationKind kind, int bays, int tunnels)
        {
            float hall0 = kind == StationKind.Start ? Bay : Bay * (2 + Mathf.Max(0, tunnels));
            return (hall0, hall0 + Bay * Mathf.Max(1, bays));
        }

        /// <param name="shopSeed">Seed of the shop stock, kept in the plan.</param>
        /// <param name="coalBoxZ">Station-space Z of the free coal box on the platform edge (by the train's porch); NaN = none.</param>
        public static StationPlan Build(StationKitSO kit, StationKind kind, int bays, int tunnels, int tiers, int segmentsPerSide, DeterministicRNG rng,
            bool signals = true, ulong shopSeed = 0, float coalBoxZ = float.NaN)
        {
            var plan = new StationPlan
            {
                Kind = kind,
                Bays = Mathf.Max(1, bays),
                Tunnels = Mathf.Max(0, tunnels),
                FacadeSegmentsPerSide = Mathf.Max(1, segmentsPerSide),
                ShopSeed = shopSeed,
            };
            int n = plan.Bays, k = plan.Tunnels;

            StationStyle style = ChooseStyle(rng, ref tiers);
            plan.Style = style;
            plan.Tiers = tiers;

            // Along the track
            float hall0;
            bool rearPortal;
            if (kind == StationKind.Start)
            {
                Put(plan, "Hall_EndDead", Span(0f), StationRole.HallEnd);
                hall0 = Bay;
                rearPortal = false;
            }
            else
            {
                hall0 = Bay * (2 + k);
                rearPortal = true;
                for (int i = 0; i < k; i++)
                    Put(plan, "Tunnel_" + TunnelVariant(rng, style), Span(Bay * (1 + i)), StationRole.Tunnel);
                Put(plan, "Gate_Vestibule", Span(Bay * (1 + k)), StationRole.Gate, gate: StationGateSide.Entry);
                plan.EntryDoorZ = Bay * (1 + k) + DoorZInGate;
            }

            float hall1 = hall0 + Bay * n;
            Put(plan, "Gate_Vestibule", Span(hall1, reverse: true), StationRole.Gate, gate: StationGateSide.Exit);
            plan.ExitDoorZ = hall1 + Bay - DoorZInGate;
            for (int i = 0; i < k; i++)
                Put(plan, "Tunnel_" + TunnelVariant(rng, style), Span(hall1 + Bay * (1 + i)), StationRole.Tunnel);

            float depth = hall1 + Bay * (2 + k);
            plan.Depth = depth;
            plan.Hall0 = hall0;
            plan.Hall1 = hall1;

            var ringZ = new List<float>();
            for (int i = 0; i <= k; i++) ringZ.Add(hall1 + Bay * (1 + i));
            if (rearPortal)
                for (int i = 0; i <= k; i++) ringZ.Add(Bay * (1 + i));
            foreach (float z in ringZ)
                Put(plan, "Tunnel_Ring" + style.Ring, new StationPose(0f, 0f, z), StationRole.TunnelRing);

            // Hall bays
            var vaults = new List<(string Name, StationPose Pose)>();
            HallZones zones = PlanHallZones(n, CoalBoxBayOf(hall0, coalBoxZ), CarrierShopBays(plan.ShopSeed), rng);
            int altar = zones.Altar;
            plan.AltarBay = altar;
            (plan.ShopFirstBay, plan.ShopLastBay) = (zones.ShopFirst, zones.ShopLast);
            (plan.CarrierShopFirstBay, plan.CarrierShopLastBay) = (zones.CarrierFirst, zones.CarrierLast);
            plan.ShopMirrored = rng.Range(0, 2) == 1;
            for (int j = 0; j < n; j++)
            {
                float a = hall0 + Bay * j;
                string v = Pick(rng, new[] { ("Plain", 5f), ("Pipes", 2f), ("Niche", 1f), ("Vent", 1f) }, style.Theme, "Hall_Vault");
                string w = Pick(rng, new[] { ("Plain", 5f), ("Windows", 2f), ("Sealed", 0.8f), ("Mural", 0.8f), ("Pipes", 2f) }, style.Theme, "Hall_WallL");
                string p = Pick(rng, new[] { ("Plain", 7f), ("Grate", 1f) }, style.Theme, "Hall_Platform");
                StationPose bay = Span(a);
                bool onAltar = altar >= 0 && (j == altar || j == altar + 1);
                if (onAltar)
                {
                    // The picks above are still drawn: the RNG stream, and so the rest of the layout, stays the same.
                    v = "Plain";
                    w = "Plain";
                    p = "Altar";
                    if (j == altar) plan.AltarPose = bay;
                }
                bool onShop = (j >= plan.ShopFirstBay && j <= plan.ShopLastBay)
                    || (j >= plan.CarrierShopFirstBay && j <= plan.CarrierShopLastBay);
                if (onShop)
                {
                    // Plain wall behind the dispensers, a solid floor under the pedestals; the draws above stay.
                    w = "Plain";
                    p = "Plain";
                }
                Put(plan, "Hall_Vault" + v, bay, StationRole.Hall, j);
                vaults.Add(("Hall_Vault" + v, bay));
                Put(plan, "Hall_WallL" + w, bay, StationRole.Hall, j, noDecor: onAltar || onShop);
                if (j != altar + 1 || altar < 0) // Hall_PlatformAltar is 16 m long: it covers the next bay's platform too
                    Put(plan, "Hall_Platform" + p, bay, StationRole.Hall, j);
                Put(plan, "Hall_TrackBed" + style.TrackBed, bay, StationRole.Hall, j);
                if (style.TrussAlong) Put(plan, "Hall_TrussAlong", bay, StationRole.HallTruss);
            }
            for (int j = 0; j <= n; j++)
            {
                float z = hall0 + Bay * j;
                Put(plan, "Hall_Rib" + style.Rib, new StationPose(0f, 0f, z), StationRole.HallRib, j);
                if (style.TrussCross > 0 && 0 < j && j < n && j % style.TrussCross == 0)
                    Put(plan, "Hall_TrussCross", new StationPose(0f, 0f, z), StationRole.HallTruss);
            }

            // Shop and the free coal box before the decor, so props keep out of their way.
            PlaceShop(kit, plan);
            PlaceCarrierShop(kit, plan);
            PlaceCoalBox(kit, plan, coalBoxZ);
            PlaceAdvisoryBoard(kit, plan);

            // Facades: one type for the whole station
            BuildFacades(plan, rng, style, rearPortal, depth);

            // Socket decor, then the light plan
            Decorate(kit, plan, rng, style, signals);
            PlaceBeacons(plan, style, rearPortal, depth);
            PlanLights(kit, plan, vaults, n);

            return plan;
        }


        private static StationStyle ChooseStyle(DeterministicRNG rng, ref int tiers)
        {
            var style = new StationStyle
            {
                Theme = ThemeNames[rng.Range(0, ThemeNames.Length)],
                Facade = FacadeTypes[rng.Range(0, FacadeTypes.Length)],
            };
            if (style.Facade == "Overhang") tiers = Mathf.Min(tiers, MaxLeaningTiers);
            tiers = Mathf.Max(1, tiers);

            style.Colonnade = rng.Range(0, 3);
            style.Rib = rng.NextFloat() < 0.5f ? "Concrete" : "Steel";
            style.Ring = rng.NextFloat() < 0.5f ? "Concrete" : "Steel";
            style.TrackBed = rng.Range(0, 3) < 2 ? "Plain" : "Drain";
            style.Tunnel = Pick(rng, new[] { ("Plain", 3f), ("Pipes", 2f), ("Cables", 1f) }, style.Theme, "Tunnel_");
            style.TrussAlong = rng.NextFloat() < 0.5f;
            style.TrussCross = new[] { 0, 2, 3 }[rng.Range(0, 3)];
            style.Buttress = style.Colonnade != 0 ? 0 : rng.Range(0, 3);
            style.FacadeButtress = style.Facade == "Pilaster" ? 1 + rng.Range(0, 2) : 0;
            style.LightPhase = rng.Range(0, 2);
            return style;
        }

        private static string TunnelVariant(DeterministicRNG rng, StationStyle style)
            => rng.NextFloat() < 0.2f ? "Niche" : style.Tunnel;


        private static void BuildFacades(StationPlan plan, DeterministicRNG rng, StationStyle style, bool rearPortal, float depth)
        {
            string ft = style.Facade;
            int tiers = plan.Tiers;
            int nside = plan.FacadeSegmentsPerSide;
            bool lean = ft == "Overhang";
            float halfWidth = Segment * 0.5f + Segment * nside;
            plan.FacadeHalfWidth = halfWidth;
            plan.FacadeHeight = Tier * (tiers + 1) + TopHeight;

            var lines = new[]
            {
                (Role: StationRole.FacadeRear, Frame: new StationPose(0f, 0f, 0f), Portal: rearPortal),
                (Role: StationRole.FacadeFront, Frame: new StationPose(0f, 0f, depth, 180f), Portal: true),
            };

            foreach (var line in lines)
            {
                // A segment extends toward -X from its origin; the portal one is centered (x = 0)
                // but its tiers start at x = 16 like a regular one.
                var segments = new List<(string Base, float TierX, StationPose Pose)>
                {
                    line.Portal
                        ? ($"Facade{ft}_BasePortal", 16f, line.Frame)
                        : ($"Facade{ft}_Base", 16f, line.Frame * new StationPose(16f, 0f, 0f)),
                };
                for (int s = 0; s < nside; s++)
                {
                    float x = -16f - Segment * s;
                    segments.Add(($"Facade{ft}_Base", x, line.Frame * new StationPose(x, 0f, 0f)));
                }
                for (int s = 0; s < nside; s++)
                {
                    float x = 16f + Segment * (s + 1);
                    segments.Add(($"Facade{ft}_Base", x, line.Frame * new StationPose(x, 0f, 0f)));
                }

                bool doorLeft = ft == "Monolith" && rng.NextFloat() < 0.5f;
                int litLeft = ft == "Ribbon" ? 2 : 0;

                foreach (var seg in segments)
                {
                    Put(plan, seg.Base, seg.Pose, line.Role);
                    for (int t = 1; t <= tiers; t++)
                    {
                        string tier = lean ? $"Tier{t}" : "Tier";
                        if (doorLeft && t >= 2 && rng.NextFloat() < 0.25f)
                        {
                            tier = "TierDoor";
                            doorLeft = false;
                        }
                        else if (litLeft > 0 && rng.NextFloat() < 0.08f)
                        {
                            tier = "TierLit";
                            litLeft--;
                        }
                        Put(plan, $"Facade{ft}_{tier}", line.Frame * new StationPose(seg.TierX, Tier * t, 0f), line.Role);
                    }
                    Put(plan, $"Facade{ft}_Top" + (lean ? tiers.ToString() : string.Empty),
                        line.Frame * new StationPose(seg.TierX, Tier * (tiers + 1), 0f), line.Role);
                }
                // No corner pieces: StationFacadeExtension continues the line flush from +/-halfWidth.
            }
            // No block side walls: never visible; only the invisible side barriers remain (StationBuilder).
        }


        /// <summary>One beacon mast outside each tunnel portal, after the facade and its accessories are placed.</summary>
        private static void PlaceBeacons(StationPlan plan, StationStyle style, bool rearPortal, float depth)
        {
            if (!BeaconMounts.TryGetValue(style.Facade, out Vector2 at))
            {
                Debug.LogError($"[StationLayout] No beacon mount for facade type '{style.Facade}' — no beacons at this station.");
                return;
            }
            if (rearPortal) plan.Beacons.Add((BeaconPose(plan, new StationPose(0f, 0f, 0f), at), true));
            plan.Beacons.Add((BeaconPose(plan, new StationPose(0f, 0f, depth, 180f), at), false));
        }

        /// <summary>Mount on one facade line; pushed out in front of a facade tower's foot if one stands at the mount x.</summary>
        private static StationPose BeaconPose(StationPlan plan, StationPose line, Vector2 at)
        {
            float outward = at.y;
            Quaternion toLine = Quaternion.Inverse(line.Rotation);
            foreach (StationPlacement it in plan.Items)
            {
                if (it.Role != StationRole.Decor || !BeaconTowerFootReach.TryGetValue(it.Module, out float reach)) continue;
                Vector3 local = toLine * (it.Pose.Position - line.Position);
                if (Mathf.Abs(local.x - at.x) > 1f || local.z > 0f || local.z < -10f) continue;
                outward = Mathf.Max(outward, -local.z + reach + BeaconTowerGap);
            }
            // Yaw 180: the mast's side arm points away from the arch.
            return line * new StationPose(at.x, 0f, -outward, 180f);
        }

        private static void Decorate(StationKitSO kit, StationPlan plan, DeterministicRNG rng, StationStyle style, bool signals)
        {
            var counts = new Dictionary<string, int>();
            var occupied = new List<Vector3>(); // x, z, radius
            var structural = new List<StationPlacement>(plan.Items);

            foreach (StationPlacement it in structural)
            {
                if (it.Role is StationRole.Hall or StationRole.Shop)
                {
                    occupied.AddRange(WorldFootprint(kit.Get(it.Module), it.Pose)); // altar and shop props keep columns and benches away
                    continue;
                }
                if (it.Role != StationRole.HallRib) continue;
                float z = it.Pose.Position.z;
                occupied.Add(new Vector3(WallLeftX + 0.3f, z, 0.75f));
                occupied.Add(new Vector3(WallRightX - 0.3f, z, 0.75f));
            }

            // Pass 1: rhythm-setting architecture (columns, buttresses).
            foreach (StationPlacement it in structural)
            {
                StationModuleEntry module = kit.Get(it.Module);
                foreach (StationSocket socket in module.Sockets)
                {
                    StationPose m = it.Pose * StationPose.At(socket);
                    bool isFacade = it.Role is StationRole.FacadeRear or StationRole.FacadeFront;

                    if (socket.Tag == "Column" && style.Colonnade > 0 && it.Bay >= 1 && it.Bay % style.Colonnade == 0)
                    {
                        TryPlace(kit, plan, occupied, counts, "Decor_ConcreteColumn", m);
                    }
                    else if (socket.Tag == "Buttress" && it.Role == StationRole.HallRib && style.Buttress > 0 && it.Bay > 0 && it.Bay % style.Buttress == 0)
                    {
                        var fp = new List<Vector3>();
                        foreach (float d in new[] { 0f, 2.5f, 5f })
                        {
                            Vector3 p = m.TransformPoint(new Vector3(0f, 0f, -d));
                            fp.Add(new Vector3(p.x, p.z, 1.2f));
                        }
                        if (!Overlaps(fp, occupied))
                        {
                            occupied.AddRange(fp);
                            plan.Items.Add(new StationPlacement("Hall_InclinedTower", m, StationRole.Decor));
                        }
                    }
                    else if (socket.Tag == "Buttress" && isFacade && style.FacadeButtress > 0)
                    {
                        if (HasFacadeTower(style, m.Position.x))
                            plan.Items.Add(new StationPlacement(FacadeTower(plan.Tiers), m, StationRole.Decor));
                    }
                }
            }

            // Pass 2: everything else, sparse and scattered.
            foreach (StationPlacement it in structural)
            {
                if (it.NoDecor) continue;
                StationModuleEntry module = kit.Get(it.Module);
                foreach (StationSocket socket in module.Sockets)
                {
                    if (socket.Tag is "Column" or "Buttress" or "LightMount" or "Light") continue;
                    string rule = socket.Tag == "Niche" ? "NicheTunnel" : socket.Tag;
                    if (!DecorRules.TryGetValue(rule, out var items)) continue;

                    string choice = Pick(rng, items, style.Theme, null, BannedNow(counts));
                    // Dropped after the pick so the RNG stream, and the rest of the layout, stays the same.
                    if (choice == null || (!signals && choice == "Decor_Signal")) continue;

                    StationPose m = it.Pose * StationPose.At(socket);
                    if (choice == "Decor_BenchRow" && socket.Tag == "Wall" && rng.NextFloat() < 0.35f)
                        m = m * new StationPose(Vector3.zero, 180f); // benches facing the wall
                    // Sockets of the end walls themselves (buffer stop, signals) are authored against them.
                    bool onEndWall = it.Role is StationRole.Gate or StationRole.HallEnd;
                    if (!onEndWall && CrossesHallEnds(kit.Get(choice), m, plan)) continue;
                    TryPlace(kit, plan, occupied, counts, choice, m);
                }
            }
        }

        private static bool TryPlace(StationKitSO kit, StationPlan plan, List<Vector3> occupied, Dictionary<string, int> counts, string choice, StationPose m)
        {
            List<Vector3> fp = WorldFootprint(kit.Get(choice), m);
            if (Overlaps(fp, occupied)) return false;

            occupied.AddRange(fp);
            counts[choice] = counts.TryGetValue(choice, out int c) ? c + 1 : 1;
            plan.Items.Add(new StationPlacement(choice, m, StationRole.Decor));
            return true;
        }

        /// <summary>
        /// True if a hall item's footprint reaches into an end wall. Footprints were only tested against each other,
        /// so benches, boards and stairs by the hall ends stood half inside the gate wall.
        /// </summary>
        private static bool CrossesHallEnds(StationModuleEntry module, StationPose m, StationPlan plan)
        {
            float z = m.Position.z;
            if (z < plan.Hall0 || z > plan.Hall1) return false;     // tunnels and facades have their own sockets

            foreach (Vector3 f in WorldFootprint(module, m))
                if (f.y - f.z < plan.Hall0 + HallEndInset || f.y + f.z > plan.Hall1 - HallEndInset)
                    return true;
            return false;
        }

        private static List<Vector3> WorldFootprint(StationModuleEntry module, StationPose m)
        {
            var result = new List<Vector3>(module.Footprint.Length);
            foreach (StationFootprint f in module.Footprint)
            {
                if (f.Radius <= 0f) continue;
                Vector3 p = m.TransformPoint(new Vector3(f.Center.x, 0f, f.Center.y));
                result.Add(new Vector3(p.x, p.z, f.Radius));
            }
            return result;
        }

        private static bool Overlaps(List<Vector3> footprint, List<Vector3> occupied)
        {
            foreach (Vector3 f in footprint)
                foreach (Vector3 o in occupied)
                {
                    float dx = f.x - o.x, dz = f.y - o.y, r = f.z + o.z;
                    if (dx * dx + dz * dz < r * r) return true;
                }
            return false;
        }

        private static HashSet<string> BannedNow(Dictionary<string, int> counts)
        {
            var banned = new HashSet<string>();
            foreach (string name in UniquePerStation)
                if (counts.TryGetValue(name, out int c) && c > 0) banned.Add(name);
            foreach (var kv in MaxPerStation)
                if (counts.TryGetValue(kv.Key, out int c) && c >= kv.Value) banned.Add(kv.Key);
            return banned;
        }


        /// <summary>Empty bays between the altar and either shop at least: the crew walks a little (a breather to talk).</summary>
        private const int ShopAltarSpacing = 1;
        /// <summary>Crew shop length in bays: both pedestal rows (at most ~11 m) and the dispensers fit in 16 m, under one lamp.</summary>
        private const int CrewShopBays = 2;
        private const int AltarLengthBays = 2;
        public const int AltarPlanAttempts = 16;

        /// <summary>Hall bays of the altar, the crew shop and the Carrier shop; -1 = none.</summary>
        public readonly struct HallZones
        {
            public readonly int Altar, ShopFirst, ShopLast, CarrierFirst, CarrierLast;

            public HallZones(int altar, int shopFirst, int shopLast, int carrierFirst, int carrierLast)
            {
                Altar = altar;
                ShopFirst = shopFirst;
                ShopLast = shopLast;
                CarrierFirst = carrierFirst;
                CarrierLast = carrierLast;
            }
        }

        // Block indices in PlanHallZones: 0 altar, 1 crew shop, 2 Carrier shop.
        private static readonly int[][] ZoneOrders2 = { new[] { 0, 1 }, new[] { 1, 0 } };
        private static readonly int[][] ZoneOrders3 =
        {
            new[] { 0, 1, 2 }, new[] { 0, 2, 1 }, new[] { 1, 0, 2 }, new[] { 1, 2, 0 }, new[] { 2, 0, 1 }, new[] { 2, 1, 0 },
        };

        /// <summary>Hall bay of the free coal box (by the parked train's rear porch), -1 when there is none.</summary>
        private static int CoalBoxBayOf(float hall0, float coalBoxZ) =>
            float.IsNaN(coalBoxZ) ? -1 : Mathf.FloorToInt((coalBoxZ - hall0) / Bay);

        /// <summary>
        /// Every station has exactly one altar (Hall_PlatformAltar, two bays), one crew shop (CrewShopBays) and, when it
        /// stocks Carrier goods, one Carrier shop (carrierBays, CarrierShopBays). All go past the parked train's coal box bay
        /// and before the exit gate bay, never into a gate bay. Their order and the empty bays around them are random: the
        /// two shops may stand apart or side by side, the altar keeps ShopAltarSpacing from both and always starts no later
        /// than one bay past the hall middle. Too short a hall drops the Carrier shop first, then the crew shop.
        /// </summary>
        public static HallZones PlanHallZones(int bays, int coalBoxBay, int carrierBays, DeterministicRNG rng)
            => PlanHallZones(bays, coalBoxBay, carrierBays, rng, out _);

        /// <param name="attempts">Random layouts tried (1..AltarPlanAttempts); AltarPlanAttempts + 1 = the flush fallback was used. For tests.</param>
        public static HallZones PlanHallZones(int bays, int coalBoxBay, int carrierBays, DeterministicRNG rng, out int attempts)
        {
            attempts = 0;
            int lo = Mathf.Max(1, coalBoxBay + 1), hi = bays - 2;
            int room = hi - lo + 1;
            if (room < AltarLengthBays)
            {
                Debug.LogError($"[{nameof(StationLayout)}] {bays} bays: no room for the two-bay altar past the train's coal box (bay {coalBoxBay}).");
                return new HallZones(-1, -1, -1, -1, -1);
            }
            int minimum = AltarLengthBays + ShopAltarSpacing + CrewShopBays;
            if (room < minimum)
            {
                Debug.LogError($"[{nameof(StationLayout)}] {bays} bays: no room for the shop past the altar; the station has no shops.");
                return new HallZones(lo + rng.Range(0, room - AltarLengthBays + 1), -1, -1, -1, -1);
            }
            carrierBays = Mathf.Max(0, carrierBays);
            if (carrierBays > 0 && room < minimum + carrierBays)
            {
                Debug.LogError($"[{nameof(StationLayout)}] {bays} bays: no room for the {carrierBays}-bay Carrier shop; the station sells no Carrier goods.");
                carrierBays = 0;
            }

            int[] lengths = { AltarLengthBays, CrewShopBays, carrierBays };
            int[][] orders = carrierBays > 0 ? ZoneOrders3 : ZoneOrders2;
            int count = orders[0].Length;
            var starts = new[] { -1, -1, -1 };
            var gaps = new int[count + 1]; // gaps[i] = empty bays before block i; gaps[count] = after the last one

            // The altar starts in the first half of the hall (one bay past the middle at the latest, so a shop sometimes fits by the train): selling Remnants must not
            // mean a long walk to the far end. Rejection-sample the random layout; fallback = altar, crew shop, Carrier shop, flush with lo.
            int altarMax = Mathf.Max(lo, bays / 2 + 1);
            for (int attempt = 0; attempt < AltarPlanAttempts; attempt++)
            {
                attempts = attempt + 1;
                int[] order = orders[rng.Range(0, orders.Length)];
                int slack = room;
                for (int i = 0; i < count; i++)
                    slack -= lengths[order[i]] + (i > 0 && (order[i] == 0 || order[i - 1] == 0) ? ShopAltarSpacing : 0);
                if (slack < 0) continue;

                // Spread the slack bays randomly before, between and after the blocks.
                Array.Clear(gaps, 0, gaps.Length);
                for (int i = 0; i < slack; i++) gaps[rng.Range(0, count + 1)]++;
                int z = lo;
                for (int i = 0; i < count; i++)
                {
                    z += gaps[i] + (i > 0 && (order[i] == 0 || order[i - 1] == 0) ? ShopAltarSpacing : 0);
                    starts[order[i]] = z;
                    z += lengths[order[i]];
                }
                if (starts[0] > altarMax) continue;
                return ToZones(starts, lengths);
            }
            attempts = AltarPlanAttempts + 1;
            starts[0] = lo;
            starts[1] = lo + AltarLengthBays + ShopAltarSpacing;
            starts[2] = carrierBays > 0 ? starts[1] + CrewShopBays : -1;
            return ToZones(starts, lengths);
        }

        private static HallZones ToZones(int[] starts, int[] lengths) => new(starts[0], starts[1], starts[1] + lengths[1] - 1,
            lengths[2] > 0 ? starts[2] : -1, lengths[2] > 0 ? starts[2] + lengths[2] - 1 : -1);

        public const float PlatformTop = 1.2f;
        // Shop rows across the platform (station x), all facing the track: two pedestal rows, the dispensers behind them.
        // The whole shop sits toward the rails (2026-11-20): the platform edge is at -3.6, the coal box by the train at
        // -5.4 (+-0.85), the wall at -16.5 stays clear (its pipes reach 0.6 m in). Aisles between the rows ~1.2 m.
        private const float ShopPedestalX = -8.2f;
        private const float ShopBackRowX = -10.4f;
        /// <summary>Dispenser origins: fronts (coal chute tray 0.75 m, adrenalin tray 0.5 m out) ~1.2 m behind the back row.</summary>
        private const float ShopCoalDispenserX = -12.85f;
        private const float ShopAdrenalinDispenserX = -12.6f;
        private const float ShopGap = 1.1f;
        private const float ShopDispenserGap = 1.6f;
        private const float ShopZoneMarginStart = 1.5f;
        private const float ShopZoneMarginEnd = 1.0f;
        // Every shop prop faces +X (the track): its local +Z front turns to station +X, its local X runs along -Z.
        private const float ShopYaw = 90f;
        private const float CoalBoxX = -5.4f;
        /// <summary>Route Advisory board x: 1 m farther from the track than the coal box.</summary>
        private const float AdvisoryBoardX = CoalBoxX - 1f;

        /// <summary>Shop prop: kit module, what it sells, half its length along the track, x of its origin.</summary>
        private readonly struct ShopProp
        {
            public readonly string Module;
            public readonly ShopCategory Category;
            public readonly float HalfAlong;
            public readonly float X;

            public ShopProp(string module, ShopCategory category, float halfAlong, float x)
            {
                Module = module;
                Category = category;
                HalfAlong = halfAlong;
                X = x;
            }

            public ShopProp AtX(float x) => new(Module, Category, HalfAlong, x);
        }

        // Kit sizes from station_kit_v2_modules.py (shop_*): half length along the track (yaw 90: module X runs along Z).
        // Shuffled per station over two rows (PlaceShop); X comes from the row.
        private static readonly ShopProp[] ShopPedestals =
        {
            new("Shop_Table", ShopCategory.Flashlights, 1.1f, ShopPedestalX),
            new("Shop_Table", ShopCategory.GrappleHooks, 1.1f, ShopPedestalX),
            new("Shop_Plinth", ShopCategory.Knives, 0.6f, ShopPedestalX),
            new("Shop_Plinth", ShopCategory.Pouches, 0.6f, ShopPedestalX),
            new("Shop_HatStand", ShopCategory.Hats, 0.95f, ShopPedestalX),
            new("Shop_TobaccoStand", ShopCategory.Cigarettes, 0.5f, ShopPedestalX),
        };

        /// <summary>
        /// Carrier goods (installations for the locomotive): the Carrier shop, a zone of its own (PlaceCarrierShop).
        /// A new one = a line here (its own stand module, or Shop_Vitrine) + its ShopCategory + its ShopGoods row.
        /// </summary>
        private static readonly ShopProp[] CarrierGoods =
        {
            new("Shop_Vitrine", ShopCategory.Harpoon, 2.2f, CarrierFrontRowX),
            new("Shop_Vitrine", ShopCategory.Coffins, 2.2f, CarrierFrontRowX),
            new("Shop_Vitrine", ShopCategory.Beacons, 2.2f, CarrierFrontRowX),
            new("Shop_Vitrine", ShopCategory.Safes, 2.2f, CarrierFrontRowX),
            // Narrow podium (1.3 m flange; the horn head pokes ~0.2 m past it). Its sign plate sits ~1.0 m in front of
            // its origin, the vitrine's ~1.95 m: shifted toward the track so the signs line up.
            new("Shop_Podium", ShopCategory.Loudspeakers, 0.7f, CarrierFrontRowX + 0.95f),
        };

        /// <summary>Carrier stands per station (2 vitrines + 2 vitrines and the podium fit two bays at CarrierShopMinGap);
        /// more goods = a seeded pick of them.</summary>
        private const int CarrierShopMaxStands = 5;
        // Carrier rows spread wide across the platform (user 2026-11-29: the stands were crammed). A vitrine spans its
        // origin x -1.35 (back) .. +1.95 (price sign). Front: sign ~1.5 m off the platform edge (-3.6). Back: ~1.2 m
        // behind it to the wall pipes (-15.9). ~3.1 m aisle between the rows.
        private const float CarrierFrontRowX = -7.0f;
        private const float CarrierBackRowX = -13.4f;
        /// <summary>Gap along the track between Carrier stands in a row (crew shop: ShopGap) when the zone has room.</summary>
        private const float CarrierShopGap = 2.0f;
        /// <summary>Tightest Carrier gap: zone bays are sized with it, rows spread up to CarrierShopGap.</summary>
        private const float CarrierShopMinGap = 1.6f;

        /// <summary>The front row gets this many shuffled pedestals, the back row the rest.</summary>
        private const int ShopFrontMin = 2, ShopFrontMax = 4;

        private static readonly ShopProp[] ShopDispenserRow =
        {
            new("Shop_DispenserCoal", ShopCategory.CoalDispenser, 0.95f, ShopCoalDispenserX),
            new("Shop_DispenserAdrenalin", ShopCategory.AdrenalinDispenser, 0.5f, ShopAdrenalinDispenserX),
        };

        /// <summary>
        /// Crew shop: two pedestal rows and the dispensers by the wall. The pedestals are shuffled from the shop seed (same
        /// on every machine): the front row takes ShopFrontMin..ShopFrontMax of them, the back row the rest. Every row is
        /// centred on the zone. Carrier goods are not here (PlaceCarrierShop).
        /// </summary>
        private static void PlaceShop(StationKitSO kit, StationPlan plan)
        {
            if (plan.ShopFirstBay < 0)
            {
                Debug.LogError($"[{nameof(StationLayout)}] {plan.Bays} bays: no room for the crew shop past the altar (needs {CrewShopBays + ShopAltarSpacing} bays more than the altar's).");
                return;
            }
            float z0 = plan.Hall0 + Bay * plan.ShopFirstBay + ShopZoneMarginStart;
            float z1 = plan.Hall0 + Bay * (plan.ShopLastBay + 1) - ShopZoneMarginEnd;
            var rng = new DeterministicRNG(DeterministicRNG.Derive(plan.ShopSeed, "ShopLayout"));
            var pedestals = new List<ShopProp>(ShopPedestals);
            rng.Shuffle(pedestals);
            int front = rng.Range(ShopFrontMin, ShopFrontMax + 1);

            var frontRow = new List<ShopProp>();
            for (int i = 0; i < front; i++) frontRow.Add(pedestals[i]);
            var backRow = new List<ShopProp>();
            for (int i = front; i < pedestals.Count; i++) backRow.Add(pedestals[i].AtX(ShopBackRowX));

            int first = plan.Items.Count;
            PlaceShopRow(kit, plan, frontRow, ShopGap, z0, z1);
            PlaceShopRow(kit, plan, backRow, ShopGap, z0, z1);
            PlaceShopRow(kit, plan, ShopDispenserRow, ShopDispenserGap, z0, z1);
            plan.ShopLampSpot = FootprintCenter(kit, plan, first);
        }

        /// <summary>Centre of the footprint bounds of plan.Items[first..]: where a zone's lamp should point. NaN if empty.</summary>
        private static Vector2 FootprintCenter(StationKitSO kit, StationPlan plan, int first)
        {
            var min = new Vector2(float.MaxValue, float.MaxValue);
            var max = new Vector2(float.MinValue, float.MinValue);
            for (int i = first; i < plan.Items.Count; i++)
                foreach (Vector3 f in WorldFootprint(kit.Get(plan.Items[i].Module), plan.Items[i].Pose))
                {
                    min = Vector2.Min(min, new Vector2(f.x - f.z, f.y - f.z));
                    max = Vector2.Max(max, new Vector2(f.x + f.z, f.y + f.z));
                }
            return min.x > max.x ? new Vector2(float.NaN, float.NaN) : (min + max) * 0.5f;
        }

        /// <summary>
        /// This station's Carrier stands, shuffled from the shop seed (same on every machine): at most
        /// CarrierShopMaxStands of CarrierGoods. Widest first, each goes to the shorter row (ties: seeded), so the
        /// vitrines split 2/2 and the narrow podium joins either row.
        /// </summary>
        private static (List<ShopProp> Front, List<ShopProp> Back) CarrierRows(ulong shopSeed)
        {
            var rng = new DeterministicRNG(DeterministicRNG.Derive(shopSeed, "CarrierShop"));
            var goods = new List<ShopProp>(CarrierGoods);
            rng.Shuffle(goods);
            goods = goods.GetRange(0, Mathf.Min(goods.Count, CarrierShopMaxStands));
            // Stable sort (OrderBy) keeps the shuffled order among equal widths.
            goods = goods.OrderByDescending(g => g.HalfAlong).ToList();
            var frontRow = new List<ShopProp>();
            var backRow = new List<ShopProp>();
            float frontLength = 0f, backLength = 0f;
            foreach (ShopProp good in goods)
            {
                bool toFront = Mathf.Approximately(frontLength, backLength) ? rng.Range(0, 2) == 0 : frontLength < backLength;
                if (toFront)
                {
                    frontRow.Add(good);
                    frontLength += good.HalfAlong * 2f;
                }
                else
                {
                    // Row X is relative to the front row (the podium's offset carries over).
                    backRow.Add(good.AtX(good.X - CarrierFrontRowX + CarrierBackRowX));
                    backLength += good.HalfAlong * 2f;
                }
            }
            return (frontRow, backRow);
        }

        /// <summary>Hall bays the Carrier shop needs for its longer row (at CarrierShopMinGap) plus the zone margins;
        /// 0 = no Carrier goods.</summary>
        private static int CarrierShopBays(ulong shopSeed)
        {
            (List<ShopProp> front, List<ShopProp> back) = CarrierRows(shopSeed);
            float length = Mathf.Max(RowLength(front, CarrierShopMinGap), RowLength(back, CarrierShopMinGap));
            return length <= 0f ? 0 : Mathf.CeilToInt((length + ShopZoneMarginStart + ShopZoneMarginEnd) / Bay);
        }

        /// <summary>Widest gap up to CarrierShopGap (at least CarrierShopMinGap) that fits the row in z0..z1.</summary>
        private static float CarrierGap(IReadOnlyList<ShopProp> row, float z0, float z1)
        {
            if (row.Count < 2) return CarrierShopGap;
            float fit = (z1 - z0 - RowLength(row, 0f)) / (row.Count - 1);
            return Mathf.Clamp(fit, CarrierShopMinGap, CarrierShopGap);
        }

        /// <summary>Carrier shop: its own zone (and lamp), two rows centred on it, mirrored with the crew shop.</summary>
        private static void PlaceCarrierShop(StationKitSO kit, StationPlan plan)
        {
            if (plan.CarrierShopFirstBay < 0) return;
            float z0 = plan.Hall0 + Bay * plan.CarrierShopFirstBay + ShopZoneMarginStart;
            float z1 = plan.Hall0 + Bay * (plan.CarrierShopLastBay + 1) - ShopZoneMarginEnd;
            (List<ShopProp> front, List<ShopProp> back) = CarrierRows(plan.ShopSeed);
            int first = plan.Items.Count;
            PlaceShopRow(kit, plan, front, CarrierGap(front, z0, z1), z0, z1);
            PlaceShopRow(kit, plan, back, CarrierGap(back, z0, z1), z0, z1);
            plan.CarrierShopLampSpot = FootprintCenter(kit, plan, first);
        }

        private static float RowLength(IReadOnlyList<ShopProp> row, float gap)
        {
            if (row.Count == 0) return 0f;
            float length = gap * (row.Count - 1);
            foreach (ShopProp prop in row) length += prop.HalfAlong * 2f;
            return length;
        }

        private static void PlaceShopRow(StationKitSO kit, StationPlan plan, IReadOnlyList<ShopProp> row, float gap, float z0, float z1)
        {
            if (row.Count == 0) return;
            float length = RowLength(row, gap);
            if (length > z1 - z0 + 0.001f)
                Debug.LogError($"[{nameof(StationLayout)}] Shop row of {row.Count} needs {length:F1} m, it has {z1 - z0:F1} m: props overlap the zone ends.");

            float z = (z0 + z1 - length) * 0.5f;
            for (int i = 0; i < row.Count; i++)
            {
                ShopProp prop = row[plan.ShopMirrored ? row.Count - 1 - i : i];
                z += prop.HalfAlong;
                if (kit.TryGet(prop.Module, out _))
                {
                    plan.ShopCategories[plan.Items.Count] = prop.Category;
                    Put(plan, prop.Module, new StationPose(prop.X, PlatformTop, z, ShopYaw), StationRole.Shop);
                }
                else
                {
                    Debug.LogError($"[{nameof(StationLayout)}] Kit has no {prop.Module}: rerun IRON MAW/Stations/Rebuild Station Kit. No {prop.Category} at this station.");
                }
                z += prop.HalfAlong + gap;
            }
        }

        /// <summary>Free coal on the platform edge by the train's porch, unless that spot is taken by the altar.</summary>
        private static void PlaceCoalBox(StationKitSO kit, StationPlan plan, float z)
        {
            if (float.IsNaN(z)) return;
            const string module = "Shop_CoalBox";
            if (!kit.TryGet(module, out StationModuleEntry entry))
            {
                Debug.LogError($"[{nameof(StationLayout)}] Kit has no {module}: no free coal at this station.");
                return;
            }
            z = Mathf.Clamp(z, plan.Hall0 + Bay * 0.5f, plan.Hall1 - Bay * 0.5f);
            var pose = new StationPose(CoalBoxX, PlatformTop, z, ShopYaw);

            var taken = new List<Vector3>();
            foreach (StationPlacement it in plan.Items)
                if (it.Role is StationRole.Hall or StationRole.Shop)
                    taken.AddRange(WorldFootprint(kit.Get(it.Module), it.Pose));
            if (Overlaps(WorldFootprint(entry, pose), taken))
            {
                Debug.LogError($"[{nameof(StationLayout)}] Coal box at z {z:F1} overlaps the altar or the shop: no free coal at this station.");
                return;
            }
            plan.CoalBoxItem = plan.Items.Count;
            Put(plan, module, pose, StationRole.Shop);
        }

        /// <summary>Gap along the track between the coal box end and the board's footprint, m.</summary>
        private const float AdvisoryGap = 1.2f;

        /// <summary>
        /// The Route Advisory board stands beside the free coal box, facing the track: toward the train first, past the
        /// other end of the box if that spot is taken (altar, shop). No coal box, no board.
        /// </summary>
        private static void PlaceAdvisoryBoard(StationKitSO kit, StationPlan plan)
        {
            const string module = "Shop_AdvisoryBoard";
            if (plan.CoalBoxItem < 0) return;
            if (!kit.TryGet(module, out StationModuleEntry entry))
            {
                Debug.LogError($"[{nameof(StationLayout)}] Kit has no {module}: rerun IRON MAW/Stations/Rebuild Station Kit (Shop Modules Only). No Route Advisory board.");
                return;
            }
            StationPlacement coal = plan.Items[plan.CoalBoxItem];
            // Shop_CoalBox is 2.8 m long, the board's feet reach 0.95 m from its center.
            const float offset = 1.4f + AdvisoryGap + 0.95f;
            var taken = new List<Vector3>();
            foreach (StationPlacement it in plan.Items)
                if (it.Role is StationRole.Hall or StationRole.Shop)
                    taken.AddRange(WorldFootprint(kit.Get(it.Module), it.Pose));
            foreach (float side in new[] { 1f, -1f })
            {
                float z = coal.Pose.Position.z + side * offset;
                if (z < plan.Hall0 + 1f || z > plan.Hall1 - 1f) continue;
                var pose = new StationPose(AdvisoryBoardX, PlatformTop, z, ShopYaw);
                if (Overlaps(WorldFootprint(entry, pose), taken)) continue;
                plan.AdvisoryBoardItem = plan.Items.Count;
                Put(plan, module, pose, StationRole.Shop);
                return;
            }
            Debug.LogError($"[{nameof(StationLayout)}] No room for the Route Advisory board beside the coal box at z {coal.Pose.Position.z:F1}.");
        }

        private static int CoalBoxBay(StationPlan plan) =>
            plan.CoalBoxItem < 0 ? -1 : Mathf.FloorToInt((plan.Items[plan.CoalBoxItem].Pose.Position.z - plan.Hall0) / Bay);

        /// <summary>
        /// All light comes from the 30 m ceiling, only over points of interest: the coal box bay, the centre of the crew
        /// shop's stands and of the Carrier shop's; the hall ends stay dark (4 station lights with the altar beam).
        /// The altar bays have only its own beam (Hall_AltarLamp) over the platform and the well.
        /// </summary>
        /// <summary>Hall_CeilingLight hood half width 1.1 + rib half width 0.5 + 0.1 m air.</summary>
        private const float LampRibClearance = 1.7f;

        private static void PlanLights(StationKitSO kit, StationPlan plan, List<(string Name, StationPose Pose)> vaults, int n)
        {
            // Light only the points of interest; the rest of the hall stays dim (each lamp also costs volumetric fog).
            // The altar has only its own narrow beam (Hall_AltarLamp, below).
            var lamps = new List<(int Bay, Vector2 Spot, StationLampKind Kind)>();

            // One lamp per shop zone, crew and Carrier, hung right over the centre of the zone's stands (the flat
            // ceiling runs from the vault arc to the platform wall; a 56 deg cone from 30 m covers two bays). Budget is
            // 4 station lights in all: coal box, 2 shops, altar beam; every lamp also costs volumetric fog.
            foreach (Vector2 spot in new[] { plan.ShopLampSpot, plan.CarrierShopLampSpot })
                if (!float.IsNaN(spot.x))
                    lamps.Add((Mathf.Clamp(Mathf.FloorToInt((spot.y - plan.Hall0) / Bay), 0, n - 1), spot, StationLampKind.Shop));
            int coal = CoalBoxBay(plan);
            if (coal >= 0 && !lamps.Exists(l => l.Bay == coal))
                lamps.Add((coal, new Vector2(float.NaN, float.NaN), StationLampKind.Coal));
            lamps.Sort((a, b) => a.Bay.CompareTo(b.Bay));

            // Gates first: if shadows are allowed, they get them.
            var gateLights = new List<(StationPose, StationLampKind)>();
            var otherLights = new List<(StationPose, StationLampKind)>();

            foreach ((int bay, Vector2 spot, StationLampKind kind) in lamps)
            {
                (string name, StationPose pose) = vaults[bay];
                var mounts = new List<StationSocket>();
                foreach (StationSocket s in kit.Get(name).Sockets)
                    if (s.Tag == "LightMount") mounts.Add(s);
                if (mounts.Count == 0)
                {
                    // Skylight vaults carry no lamp mount: their own shaft light stands in for the lamp.
                    foreach (StationSocket s in kit.Get(name).Sockets)
                        if (s.Tag == "Light") otherLights.Add((pose * StationPose.At(s), kind));
                    continue;
                }

                StationPose mount = pose * StationPose.At(mounts[Mathf.Min(1, mounts.Count - 1)]);
                if (!float.IsNaN(spot.x))
                {
                    // Ribs cross the ceiling on every bay seam (0.5 m half width): slide the 1.1 m hood clear of the
                    // nearest one. From 30 m up that moves the pool by under 2 m.
                    float rib = plan.Hall0 + Bay * Mathf.Round((spot.y - plan.Hall0) / Bay);
                    float z = spot.y;
                    if (Mathf.Abs(z - rib) < LampRibClearance) z = rib + (z >= rib ? LampRibClearance : -LampRibClearance);
                    mount = new StationPose(new Vector3(spot.x, mount.Position.y, z), mount.Yaw);
                }
                plan.Items.Add(new StationPlacement("Hall_CeilingLight", mount, StationRole.Light, bay));
                foreach (StationSocket s in kit.Get("Hall_CeilingLight").Sockets)
                    if (s.Tag == "Light")
                        (bay == 0 || bay == n - 1 ? gateLights : otherLights).Add((mount * StationPose.At(s), kind));
            }

            plan.Lights.AddRange(gateLights);
            plan.Lights.AddRange(otherLights);

            if (plan.AltarBay < 0) return;
            foreach (StationSocket s in kit.Get("Hall_PlatformAltar").Sockets)
            {
                if (s.Tag != "AltarLamp") continue;
                StationPose lamp = plan.AltarPose * StationPose.At(s);
                plan.Items.Add(new StationPlacement("Hall_AltarLamp", lamp, StationRole.Light, plan.AltarBay));
                foreach (StationSocket ls in kit.Get("Hall_AltarLamp").Sockets)
                    if (ls.Tag == "Light") plan.Beams.Add(lamp * StationPose.At(ls));
            }
        }


        /// <summary>Module spanning [a, a+8] along the track; reverse rotates 180 degrees with origin at the far end.</summary>
        private static StationPose Span(float a, bool reverse = false)
            => reverse ? new StationPose(0f, 0f, a + Bay, 180f) : new StationPose(0f, 0f, a);

        private static void Put(StationPlan plan, string module, StationPose pose, StationRole role, int bay = -1, StationGateSide gate = StationGateSide.None, bool noDecor = false)
            => plan.Items.Add(new StationPlacement(module, pose, role, bay, gate, noDecor));

        private static string Pick(DeterministicRNG rng, (string Name, float Weight)[] items, string theme, string prefix = null, HashSet<string> banned = null)
        {
            Themes.TryGetValue(theme ?? string.Empty, out var multipliers);
            float total = 0f;
            Span<float> weights = stackalloc float[items.Length];
            for (int i = 0; i < items.Length; i++)
            {
                string name = items[i].Name;
                string full = name == null ? NoneKey : prefix + name;
                if (name != null && banned != null && banned.Contains(full))
                {
                    weights[i] = -1f;
                    continue;
                }
                float mult = multipliers != null && multipliers.TryGetValue(full, out float m) ? m : 1f;
                weights[i] = items[i].Weight * mult;
                total += weights[i];
            }
            if (total <= 0f) return null;

            float r = rng.NextFloat() * total;
            string last = null;
            for (int i = 0; i < items.Length; i++)
            {
                if (weights[i] < 0f) continue;
                last = items[i].Name;
                r -= weights[i];
                if (r <= 0f) return last;
            }
            return last;
        }

        private static int PyMod(int a, int m) => ((a % m) + m) % m;

        /// <summary>Whether a facade Buttress socket at station-space x carries an inclined tower (also used by the
        /// endless facade extension, so the rhythm continues past the real facade).</summary>
        public static bool HasFacadeTower(StationStyle style, float stationX)
            => style.FacadeButtress > 0 && PyMod(Mathf.RoundToInt(-stationX / Segment), style.FacadeButtress) == 0;

        public static string FacadeTower(int tiers)
            => Tier * (tiers + 1) >= 128f + 32f ? "Exterior_InclinedTower128" : "Exterior_InclinedTower64";
    }
}
