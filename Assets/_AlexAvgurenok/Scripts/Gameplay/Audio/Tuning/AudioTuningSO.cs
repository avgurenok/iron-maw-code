using System;
using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Every per-sound volume and reach that used to sit in prefab inspectors, one section per system.
    /// Which clip plays stays on the component (SFXType); HOW LOUD and HOW FAR lives here.
    /// A single prefab that must differ adds a <see cref="SfxOverride"/> field instead of editing this asset.
    /// Asset: Settings/Audio/AudioTuning (Preloaded Assets of Player Settings and every Web Build Profile).
    /// Add a section = a nested [Serializable] class + one field; keep the defaults equal to the old prefab values.
    /// </summary>
    [CreateAssetMenu(fileName = "AudioTuning", menuName = "IRON MAW/Audio/Audio Tuning")]
    public class AudioTuningSO : PreloadedSettings<AudioTuningSO>
    {
        [SerializeField] private HeldItemsSection _heldItems = new();
        [SerializeField] private StationSection _station = new();

        public HeldItemsSection HeldItems => _heldItems;
        public StationSection Station => _station;
        public LegConditionsSection LegConditions => _legConditions;
        [SerializeField] private LegConditionsSection _legConditions = new();
        public OwlSection Owl => _owl;
        public HunterSection Hunter => _hunter;
        public MeatDogSection MeatDog => _meatDog;
        public PersecutorSection Persecutor => _persecutor;

        [SerializeField] private OwlSection _owl = new();
        [SerializeField] private HunterSection _hunter = new();
        [SerializeField] private MeatDogSection _meatDog = new();
        [SerializeField] private PersecutorSection _persecutor = new();

        public AnomaliesSection Anomalies => _anomalies;
        [SerializeField] private AnomaliesSection _anomalies = new();

        public WardrobeSection Wardrobe => _wardrobe;
        [SerializeField] private WardrobeSection _wardrobe = new();

        /// <summary>
        /// Main-menu wardrobe (outfit meta shop). UI sounds (2D, UI bus): menu code never plays an SFXType. Empty slots (None) fall back to the
        /// sound named in their tooltip, so the shop is never mute while its own sounds are not made yet.
        /// </summary>
        [Serializable]
        public class WardrobeSection
        {
            [Tooltip("The wardrobe opens (entry clicked). None = menu Click.")]
            public UiCue open = new(UISoundType.None, 1f);
            [Tooltip("The wardrobe closes (X, TAB, Esc). None = menu CardCollapse.")]
            public UiCue close = new(UISoundType.None, 1f);
            [Tooltip("The pointer brushes a hanging piece or the entry hanger (it swings). None = menu Hover.")]
            public UiCue brush = new(UISoundType.None, 1f);
            [Tooltip("Each brush plays at a random pitch (and speed) in 1 ± this, so repeated brushes don't tire the ear. 0 = always the same.")]
            [Range(0f, 0.3f)] public float brushPitchJitter = 0.1f;
            [Tooltip("A piece is picked; the receipt reprints. None = menu CardRaise.")]
            public UiCue select = new(UISoundType.None, 1f);
            [Tooltip("Each select plays at a random pitch (and speed) in 1 ± this. 0 = always the same.")]
            [Range(0f, 0.3f)] public float selectPitchJitter = 0.1f;
            [Tooltip("BUY succeeded. None = UI CashRegisterPurchase0.")]
            public UiCue buy = new(UISoundType.None, 1f);
            [Tooltip("BUY refused: not enough Sovereigns. None = UI PurchaseRefusal0.")]
            public UiCue denied = new(UISoundType.None, 1f);
            [Tooltip("The PAID stamp lands on the receipt. None = silent.")]
            public UiCue stamp = new(UISoundType.None, 1f);
            [Tooltip("WEAR: the piece goes on. None = menu Click.")]
            public UiCue wear = new(UISoundType.None, 1f);
            [Tooltip("Each WEAR plays at a random pitch (and speed) in 1 ± this. 0 = always the same.")]
            [Range(0f, 0.3f)] public float wearPitchJitter = 0.1f;
            [Tooltip("One step of the balance sticker counting (rate-limited). None = silent.")]
            public UiCue countTick = new(UISoundType.None, 0.5f);
            [Tooltip("The balance went up (Sovereigns earned, shown on the sticker). None = silent.")]
            public UiCue credit = new(UISoundType.None, 1f);
            [Tooltip("A premium sparkle twinkles. None = silent.")]
            public UiCue sparkle = new(UISoundType.None, 0.4f);
        }

        /// <summary>Anomalous Remnants: the 3D loop each curse hums while the item exists (None = silent).</summary>
        [Serializable]
        public class AnomaliesSection
        {
            [Tooltip("Lure curse loop.")]
            public SfxCue loopLure = new(SFXType.None, 0.7f, 2f, 35f);
            [Tooltip("Drain curse loop.")]
            public SfxCue loopDrain = new(SFXType.None, 0.7f, 2f, 35f);
            [Tooltip("Beacon curse loop.")]
            public SfxCue loopBeacon = new(SFXType.None, 0.7f, 2f, 35f);
            [Tooltip("Cold curse loop.")]
            public SfxCue loopCold = new(SFXType.None, 0.7f, 2f, 35f);
            [Tooltip("Sticky curse loop.")]
            public SfxCue loopSticky = new(SFXType.None, 0.7f, 2f, 35f);

            [Tooltip("Reach (min/max distance) multiplier while the Remnant lies or is carried inside a train boarding zone.")]
            [Range(0.1f, 1f)] public float trainReachScale = 0.5f;
            [Tooltip("Volume multiplier while the Remnant is inside a train boarding zone.")]
            [Range(0.1f, 1f)] public float trainVolumeScale = 0.8f;

            public SfxCue LoopFor(AnomalyType type) => type switch
            {
                AnomalyType.Lure => loopLure,
                AnomalyType.Drain => loopDrain,
                AnomalyType.Beacon => loopBeacon,
                AnomalyType.Cold => loopCold,
                AnomalyType.Sticky => loopSticky,
                _ => default,
            };
        }

        /// <summary>Owl: every cue is one-shot 3D. Two sounds share a clip on purpose (tick = death, call = leave).</summary>
        [Serializable]
        public class OwlSection
        {
            public SfxCue call = new(SFXType.CuckooSingle0, 1f, SpatialPreset.CreatureCall);
            public SfxCue leave = new(SFXType.CuckooSingle0, 1f, SpatialPreset.CreatureCall);
            [Tooltip("Heard only by the locked target.")]
            public SfxCue lockTick = new(SFXType.CuckooTick0, 1f, SpatialPreset.CreatureLoud);
            [Min(0.1f)] public float lockTickInterval = 1.1f;
            public SfxCue flap = new(SFXType.OwlFlap0, 1f, SpatialPreset.CreatureLoud);
            public SfxCue diveCommit = new(SFXType.OwlDive0, 1f, SpatialPreset.CreatureLoud);
            public SfxCue skimCommit = new(SFXType.OwlSkim0, 1f, SpatialPreset.CreatureLoud);
            public SfxCue feint = new(SFXType.OwlFeint0, 1f, SpatialPreset.CreatureLoud);
            public SfxCue kill = new(SFXType.OwlKill0, 1f, SpatialPreset.CreatureLoud);
            public SfxCue miss = new(SFXType.OwlMiss0, 1f, SpatialPreset.CreatureLoud);
            public SfxCue wound = new(SFXType.OwlWound0, 1f, SpatialPreset.CreatureLoud);
            public SfxCue death = new(SFXType.CuckooTick0, 1f, SpatialPreset.CreatureLoud);
            [Tooltip("Dead owl hitting the ground.")]
            public SfxCue corpseLand = new(SFXType.CorpseFalls0, 1f, 1f, 90f);
        }

        /// <summary>Hunter: all on SFXBus.Monster. Occlusion (muffling behind the hull) stays on the prefab components.</summary>
        [Serializable]
        public class HunterSection
        {
            [Header("Random barks")]
            public SFXRangePicker barkPool = new(SFXType.HunterRandomSound0, SFXType.HunterRandomSound3, SFXType.Defrost0);
            public SfxTune bark = new(0.9f, 10f, 100f);
            [Range(0f, 0.3f)] public float barkVolumeVariance = 0.1f;
            public Vector2 barkPitch = new(0.9f, 1.08f);

            [Header("Spawn and catch")]
            [Tooltip("At spawn, ~90 m back along the trail: needs a far reach.")]
            public SfxCue spawnCue = new(SFXType.HunterRandomSound3, 1f, 30f, 220f);
            [Tooltip("The victim hears it in 2D (flag on TrailHunterVoice); everyone else in 3D with this reach.")]
            public SfxCue caught = new(SFXType.HunterJumpscare0, 1f, 15f, 220f);

            [Header("Footsteps")]
            public SFXRangePicker stepPool = new(SFXType.SnowFootstep0, SFXType.SnowFootstep10);
            public SfxTune step = new(0.45f, 3f, 65f);
            [Range(0f, 0.3f)] public float stepVolumeVariance = 0.2f;
            public Vector2 stepPitch = new(0.86f, 0.95f);

            [Header("Hum loop (one for all hunters, nearest wins)")]
            public SFXType humSfx = SFXType.HunterHum0;
            [Tooltip("No hum beyond this. Also the loop's rolloff min (the curve drives volume).")]
            public float humStartDistance = 100f;
            [Tooltip("Full volume closer than this.")]
            public float humFullDistance = 18f;
            [Tooltip("0 = edge of hearing, 1 = point blank.")]
            public AnimationCurve humVolumeCurve = AnimationCurve.EaseInOut(0f, 0f, 1f, 1f);
            [Range(0f, 1f)] public float humMaxVolume = 1f;
            [Tooltip("x = edge of hearing, y = point blank.")]
            public Vector2 humPitch = new(0.82f, 1.06f);
            [Range(0f, 1f), Tooltip("Hum multiplier during a lunge: absence is the warning.")]
            public float humLungeMultiplier = 0.08f;
            [Min(0.01f)] public float humLungeBlendSpeed = 8f;
            public UnityEngine.AudioRolloffMode humRolloff = UnityEngine.AudioRolloffMode.Linear;
            public float humFadeOutSeconds = 2f;
        }

        /// <summary>Meat dog: bite and growl are unassigned today (silent) - pick a clip here to enable them.</summary>
        [Serializable]
        public class MeatDogSection
        {
            public SfxCue wound = new(SFXType.MeatDogHit0, 0.9f, SpatialPreset.Creature);
            public SfxCue death = new(SFXType.MeatDogDeath0, 0.9f, SpatialPreset.Creature);
            public SfxCue bite = new(SFXType.None, 0.9f, SpatialPreset.Creature);
            [Tooltip("One random herd member growls every 7-14 s while it charges.")]
            public SfxCue growl = new(SFXType.None, 0.9f, SpatialPreset.Creature);
        }

        /// <summary>Track blockages: all None today (silent). Reach stays on the prefab AudioSources; only clip + volume are used.</summary>
        [Serializable]
        public class BlockagesSection
        {
            [Tooltip("3D loop on each digging player, snow pile.")]
            public SfxCue pileDigLoop = new(SFXType.None, 0.8f, SpatialPreset.World);
            [Tooltip("3D loop on each digging player, wreck.")]
            public SfxCue wreckDigLoop = new(SFXType.None, 0.8f, SpatialPreset.World);
            [Tooltip("One-shot where the pile gives way.")]
            public SfxCue pileCleared = new(SFXType.None, 1f, SpatialPreset.World);
            [Tooltip("One-shot where the wreck tips off the rails.")]
            public SfxCue wreckCleared = new(SFXType.None, 1f, SpatialPreset.World);

            public SfxCue DigLoopFor(TrackBlockageKind kind) => kind == TrackBlockageKind.Wreck ? wreckDigLoop : pileDigLoop;
            public SfxCue ClearedFor(TrackBlockageKind kind) => kind == TrackBlockageKind.Wreck ? wreckCleared : pileCleared;
        }

        public BlockagesSection Blockages => _blockages;
        [SerializeField] private BlockagesSection _blockages = new();

        /// <summary>Persecutor: both feast cues are unassigned today (silent).</summary>
        [Serializable]
        public class PersecutorSection
        {
            [Tooltip("Eating a piece (limb, small scrap).")]
            public SfxCue feastPiece = new(SFXType.None, 1f, 25f, 120f);
            [Tooltip("Eating a whole body.")]
            public SfxCue feastBody = new(SFXType.None, 1f, 25f, 300f);
        }

        [Serializable]
        public class HeldItemsSection
        {
            [Header("Base item (HeldItemBase)")]
            public SfxTune pickup = new(0.8f, SpatialPreset.ItemLoud);
            public SfxTune use = new(0.8f, SpatialPreset.ItemLoud);
            public SfxTune throwItem = new(0.6f, SpatialPreset.ItemLoud);
            public SfxTune pickupFriction = new(0.5f, SpatialPreset.ItemLoud);
            public SfxTune refused = new(0.45f, SpatialPreset.ItemLoud);
            public SfxTune fall = new(0.8f, SpatialPreset.ItemImpact);
            [Range(0f, 1f), Tooltip("Volume multiplier when listener and item are on opposite sides of the train hull.")]
            public float occludedVolumeMultiplier = 0.85f;
            [Tooltip("Low-pass cutoff when occluded.")]
            public float occludedLowPassCutoffHz = 1300f;

            [Header("Knife")]
            public SfxTune knifeSwing = new(0.6f, SpatialPreset.Item);
            public SfxTune knifeFleshHit = new(0.9f, SpatialPreset.Item);
            public SfxTune knifeButcher = new(0.9f, SpatialPreset.Item);
            public SfxTune knifeSelfCutStroke = new(0.85f, SpatialPreset.Item);

            [Header("Meat, Pouch, Hat")]
            public SfxTune meatLand = new(0.8f, SpatialPreset.ItemImpact);
            public SfxTune pouchDump = new(0.8f, SpatialPreset.ItemImpact);
            public SfxTune hatWear = new(1f, SpatialPreset.Item);

            [Header("Cigarettes")]
            public SfxTune cigaretteInhale = new(0.7f, SpatialPreset.ItemQuiet);
            public SfxTune cigaretteExhale = new(0.7f, SpatialPreset.ItemQuiet);
            public SfxTune packLid = new(0.7f, SpatialPreset.ItemQuiet);
            public SfxTune packDraw = new(0.8f, SpatialPreset.ItemQuiet);
        }

        /// <summary>
        /// Everything that sounds at a station: which clip (SFXType), how loud, how far. Components read it by
        /// name; an unset cue (None) is silent.
        /// </summary>
        /// <summary>Route advisory board: sheet reading (local, 2D-ish) and the reroll (networked, whole station).</summary>
        [Serializable]
        public class LegConditionsSection
        {
            [Tooltip("Local: a sheet is picked up to read (both sheets).")]
            public SfxCue readSheet = new(SFXType.PaperSheetActivation0, 1f, 1f, 8f);
            [Tooltip("Local: the sheet is put down.")]
            public SfxCue putDownSheet = new(SFXType.PaperSheetFall0, 1f, 1f, 8f);
            [Tooltip("Networked at the board: the old sheet torn off and crumpled (small).")]
            public SfxCue crumple = new(SFXType.PaperPickingUp0, 1f, 2f, 60f);
            [Tooltip("Networked: global reroll sound, plays 2D (stereo, no falloff) for every player; reach is ignored. None = silent.")]
            public SfxCue reroll = new(SFXType.None, 1f, 2f, 60f);
            [Tooltip("Networked, 3D: Starfall comet hits the ground (every peer hears it at the landing point; falls land 150-420 m away, so the reach is large). None = silent until a clip is picked.")]
            public SfxCue starfallImpact = new(SFXType.None, 1f, 60f, 700f);
        }

        [Serializable]
        public class StationSection
        {
            [Header("Altar")]
            public SfxCue altarAccept = new(SFXType.RemnantDeposit0, 1f, SpatialPreset.Altar);
            public SfxCue altarReject = new(SFXType.RemnantReject0, 1f, SpatialPreset.Altar);
            [Tooltip("Deposit that only filled a requisition. None = the accept cue.")]
            public SfxCue altarRequisition = new(SFXType.None, 1f, SpatialPreset.Altar);
            [Tooltip("Requisition filled at the well. None = silent.")]
            public SfxCue requisitionComplete = new(SFXType.None, 1f, SpatialPreset.Altar);

            [Header("Altar well")]
            [Tooltip("3D wind hum at the mouth; distance = how far it carries.")]
            public SfxCue wellHum = new(SFXType.AltarWellRumbling0, 0.7f, SpatialPreset.Machinery);
            [Tooltip("2D hum while the local player falls in the shaft (spatial ignored).")]
            public SfxCue wellFall = new(SFXType.AltarWellRumbling0, 1f, SpatialPreset.Machinery);

            [Header("Shop")]
            public SfxCue shopPurchase = new(SFXType.CashRegisterPurchase0, 1f, SpatialPreset.World);
            public SfxCue shopDenied = new(SFXType.PurchaseRefusal0, 1f, SpatialPreset.World);

            [Header("Gates")]
            public SfxCue gateOpenStart = new(SFXType.GateOpening0, 0.6f, SpatialPreset.StationGate);
            public SfxCue gateCloseStart = new(SFXType.GateClosing0, 0.6f, SpatialPreset.StationGate);
            [Tooltip("The leaves meet and the gate is fully shut.")]
            public SfxCue gateClosed = new(SFXType.GateClosed0, 0.6f, SpatialPreset.StationGate);
        }
    }
}
