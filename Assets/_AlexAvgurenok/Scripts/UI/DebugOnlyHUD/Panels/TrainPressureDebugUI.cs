using Avgurenok.API;
using Avgurenok.Gameplay;
using System;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Avgurenok.UI
{
    /// <summary>
    /// Firebox readout as printed by the terminal for the crew — pressure, regulator, relief
    /// valve, line speed. Doubles as the prototype's debug view of TrainPressureSystem and
    /// TrainAuthority, so wording stays in-fiction but values stay literal.
    /// Every value here comes from a NetworkVariable, so all four panels agree — nothing is
    /// re-derived locally. Appears once the loading screen has fully faded out. F3 conceals.
    /// </summary>
    [DefaultExecutionOrder(1000)]
    public class TrainPressureDebugUI : IntroGatedDebugOverlay
    {
        [Header("Targets — resolved automatically if left empty")]
        [SerializeField] private TrainPressureSystem _pressureSystem;
        [SerializeField] private TrainAuthority _trainAuthority;

        [Header("Bleed Alarm")]
        [Tooltip("Blinks per second while the regulator is bleeding pressure. Deliberately fast — it must read as an alarm, not as ambience.")]
        [SerializeField, Range(1f, 12f)] private float _alarmBlinkHz = 5f;
        [Tooltip("Bleed rate (pressure/sec) below which the boiler counts as not paying for the lever.")]
        [SerializeField, Range(0.01f, 1f)] private float _bleedEpsilon = 0.05f;
        [Tooltip("Onboarding aid: also alarm when the lever is off neutral but drain is still frozen, so the crew learns it is armed before it costs them. Turn off for production.")]
        [SerializeField] private bool _warnOnArmedRegulator = true;

        protected override Key DefaultToggleKey => Key.F3;


        private const int PanelX = 10;
        private const int PanelY = 10;
        private const int PanelWidth = 330;
        private const int BarHeight = 12;
        private const int Padding = 10;
        private const int LeaderWidth = 38;
        private const int BarSpacing = 6;

        // Rows AFTER the header+pressure+bar block: regulator, drain/alarm, valve, firebox,
        // line speed, terminal, conceal. The drain row is ALWAYS occupied — it shows the quiet
        // baseline cost and is taken over by the alarm — so the panel never resizes under
        // ControlsHintUI. Same rule for the firebox row: it states 100% rather than vanishing.
        private const int TrailingRowCount = 7;

        // Safety margin against GUI skin quirks (margin/padding creep, sub-pixel BeginArea
        // clipping). A few px of empty space at the bottom is free; a clipped row is not.
        private const int SafetyMargin = 12;

        /// <summary>
        /// Height this panel occupies — ControlsHintUI stacks itself under it. Must match
        /// DrawOverlay()'s actual GUILayout calls row-for-row, or content gets clipped by
        /// BeginArea (each row style has fixedHeight = RowHeight, header = RowHeight + 4).
        /// </summary>
        public const int TotalHeight =
            Padding * 2                          // top + bottom panel padding
            + (RowHeight + 4)                    // header
            + RowHeight + BarHeight + BarSpacing // pressure label + bar + its trailing Space(6)
            + TrailingRowCount * RowHeight        // regulator / drain / valve / line speed / terminal / conceal
            + SafetyMargin;


        private readonly Lazy<IRuntimeRegistry> _registry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private IDisposable _pressureSubscription;
        private IDisposable _authoritySubscription;

        private void Start()
        {
            // 🔧 Registry lookup instead of FindAnyObjectByType — that scans every loaded
            // object in the scene and shows up as a multi-ms hitch once the world gets big.
            if (_pressureSystem == null)
            {
                _pressureSubscription = _registry.Value.Slot<TrainPressureSystem>().Bind(pressure => { _pressureSystem = pressure; return () => _pressureSystem = null; });
            }

            if (_trainAuthority == null)
            {
                _authoritySubscription = _registry.Value.Slot<TrainAuthority>().Bind(train => { _trainAuthority = train; return () => _trainAuthority = null; });
            }
        }

        private void OnDestroy()
        {
            _pressureSubscription?.Dispose();
            _authoritySubscription?.Dispose();
        }


        protected override void DrawOverlay()
        {
            bool linked = _pressureSystem != null;

            float pressure = linked ? _pressureSystem.CurrentPressure : 0f;
            float scale = linked ? _pressureSystem.MaxPressure : 100f;
            float throttle = linked ? _pressureSystem.NormalizedThrottle : 0f;
            bool valve = linked && _pressureSystem.IsReliefValveOpen;
            PressureZone zone = linked ? _pressureSystem.CurrentZone : PressureZone.Normal;
            float speed = _trainAuthority != null ? _trainAuthority.SyncSpeed.Value : 0f;
            float nominalSpeed = _trainAuthority != null ? _trainAuthority.NominalSpeed : 0f;
            float critical = linked ? _pressureSystem.CriticalThreshold : 30f;

            // Three separate truths, and the panel used to collapse them into two: the lever is off
            // centre, the boiler is paying a SURCHARGE for it, and the boiler is paying anything at
            // all. Restraining is now surcharge-free (TrainPressureSystem.ThrottleDrainFor), so
            // "bleed == 0" no longer means "lever centred" — it is true for the whole RESTRAIN half.
            // Read the throttle for deflection, the surcharge only for the ADVANCE price. 🩸
            float bleed = linked ? _pressureSystem.ThrottleDrainPerSecond : 0f;
            float totalDrain = linked ? _pressureSystem.TotalDrainPerSecond : 0f;
            bool bleeding = bleed > _bleedEpsilon;
            bool restraining = throttle < -ThrottleNeutralEpsilon;

            // Armed still means "off neutral before the drain has been unfrozen" — the onboarding
            // case. It must NOT swallow restraining, which is a deliberate, permanently-legal state.
            bool armed = _warnOnArmedRegulator
                         && Mathf.Abs(throttle) > ThrottleNeutralEpsilon
                         && !bleeding && !restraining;

            // Any deflection blinks: the lever off centre always means the run is deviating from
            // what was set, whether the price is steam (ADVANCE) or ground (RESTRAIN).
            bool alarm = bleeding || restraining || armed;

            Rect panel = new(PanelX, PanelY, PanelWidth, TotalHeight);
            DrawPanelChrome(panel);

            GUILayout.BeginArea(new Rect(
                PanelX + Padding, PanelY + Padding,
                PanelWidth - Padding * 2, TotalHeight - Padding * 2));

            // The object number is Institute bookkeeping — it has no business on a crew panel.
            GUILayout.Label(RecordSlipped ? "[ BOILER TELEMETRY · OBJECT 14 ]" : "[ BOILER TELEMETRY ]", HeaderStyle);

            DrawPressure(pressure, scale, zone);
            DrawRegulator(throttle, bleed, bleeding, alarm);
            DrawDrain(totalDrain, bleed, bleeding, restraining, armed);
            DrawValve(valve);
            DrawFirebox(pressure, critical);
            GUILayout.Label(Leader("LINE SPEED", SpeedText(speed, nominalSpeed), LeaderWidth), LabelStyle);
            GUILayout.Label(Leader("TERMINAL", TerminalRole(), LeaderWidth), DimStyle);
            GUILayout.Label($"[{ActiveToggleKey} CONCEAL]", FaintStyle);

            GUILayout.EndArea();
        }


        private void DrawPressure(float pressure, float scale, PressureZone zone)
        {
            Color zoneColour = ZoneColour(zone);

            GUILayout.Label(Leader("PRESSURE", $"{pressure:F1} / {scale:F0}  {ZoneText(zone)}", LeaderWidth),
                Tint(DynamicStyle, zoneColour));

            Rect barBg = GUILayoutUtility.GetRect(PanelWidth - Padding * 2, BarHeight);
            GUI.color = IronMawUIPalette.BarBackground;
            GUI.DrawTexture(barBg, Texture2D.whiteTexture);

            float fill = scale > 0f ? Mathf.Clamp01(pressure / scale) : 0f;
            Rect barFill = new(barBg.x, barBg.y, barBg.width * fill, barBg.height);
            GUI.color = zoneColour;
            GUI.DrawTexture(barFill, Texture2D.whiteTexture);
            GUI.color = Color.white;

            GUILayout.Space(6);
        }

        // Red the moment the lever leaves neutral — the price may be steam or ground, but the
        // decision has been made either way. The rate is only printed for ADVANCE, which is the
        // only half of the lever that actually carries a surcharge.
        private void DrawRegulator(float throttle, float bleed, bool bleeding, bool alarm)
        {
            string value = bleeding
                ? $"{ThrottleText(throttle)}  -{bleed:F1}/s"
                : ThrottleText(throttle);

            GUILayout.Label(Leader("REGULATOR", value, LeaderWidth),
                alarm ? Tint(DynamicStyle, AlarmColour()) : LabelStyle);
        }

        // One row, four jobs: quiet running cost, "armed but not yet billing", the ADVANCE bleed,
        // and the RESTRAIN trade. Never blank — a row that appears and vanishes shoves the panel
        // around and reads as a glitch.
        //
        // The RESTRAIN banner deliberately does NOT say "centre the lever". Restraining now costs
        // LESS steam than cruising; what it spends is ground, and a panel that screams about steam
        // there would teach the crew the opposite of the truth. It names the real bill instead. 🧭
        private void DrawDrain(float totalDrain, float bleed, bool bleeding, bool restraining, bool armed)
        {
            if (!bleeding && !restraining && !armed)
            {
                GUILayout.Label(Leader("BOILER DRAIN", $"-{totalDrain:F1}/s", LeaderWidth), DimStyle);
                return;
            }

            string message;
            if (bleeding) message = $">> BLEEDING {bleed:F1}/s - CENTRE LEVER <<";
            // Kept the same character length as the BLEEDING banner — the alarm row must not
            // change width as the lever crosses centre, or the blink reads as a layout jump.
            else if (restraining) message = $">> HOLDING -{totalDrain:F1}/s - GROUND LOST <<";
            else message = ">> REGULATOR ARMED - IT WILL COST <<";

            GUILayout.Label(message, Tint(AlarmStyle, AlarmColour()));
        }

        // The boiler heats the crew (PlayerWarmth): full above the critical zone, fading below, none when dead.
        private void DrawFirebox(float pressure, float critical)
        {
            bool cold = pressure < critical;

            string value = pressure <= 0f ? "DEAD - NO HEAT"
                : cold ? "LOW - HEAT FADING"
                : "WARM - HEATING";

            Color colour = cold
                ? IronMawUIPalette.Pulse(IronMawUIPalette.CorruptedBright)
                : IronMawUIPalette.HealthyDim;

            GUILayout.Label(Leader("FIREBOX", value, LeaderWidth), Tint(DynamicStyle, colour));
        }

        private void DrawValve(bool open)
        {
            Color colour = open
                ? IronMawUIPalette.Pulse(IronMawUIPalette.CorruptedBright)
                : IronMawUIPalette.HealthyDim;

            GUILayout.Label(Leader("RELIEF VALVE", open ? "OPEN / VENTING" : "CLOSED", LeaderWidth),
                Tint(DynamicStyle, colour));
        }


        // Hard square wave, not a sine pulse — the eye catches a switch far faster than a fade,
        // and this must not be mistaken for the relief valve's slow breathing. ⚠️
        private Color AlarmColour()
        {
            bool on = Mathf.Repeat(AlarmTime * _alarmBlinkHz, 1f) < 0.5f;

            return on
                ? IronMawUIPalette.CorruptedBright
                : Color.Lerp(IronMawUIPalette.CorruptedBright, Color.black, 0.72f);
        }

        // Phase runs off server time, so every operator's panel flashes on the same beat — the
        // alarm is one event happening on the train, not four unrelated flickers. 🕰️
        private static float AlarmTime =>
            NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening
                ? NetworkManager.Singleton.ServerTime.TimeAsFloat
                : Time.unscaledTime;


        private GUIStyle AlarmStyle { get; set; }

        protected override void OnStylesCreated()
        {
            AlarmStyle = new GUIStyle(LabelStyle) { fontStyle = FontStyle.Bold };
        }


        // Shared by the readout and the armed check, so the row can never print "AS SET" in red.
        private const float ThrottleNeutralEpsilon = 0.01f;

        // "Any change of speed is paid for from the firebox" — the panel states the demand,
        // never the cost. The crew works that part out themselves.
        private static string ThrottleText(float throttle)
        {
            if (throttle > ThrottleNeutralEpsilon) return $"+{throttle:F2} ADVANCE";
            if (throttle < -ThrottleNeutralEpsilon) return $"{throttle:F2} RESTRAIN";
            return "0.00 AS SET";
        }

        // The percentage is what the crew actually needs when deciding whether to step off, and it
        // is taken from the REAL synced speed, not from the lever's theoretical multiplier — a
        // sagging boiler slows the train too, and a panel reading "100%" off a centred lever while
        // the train crawls on 20 pressure would be worse than printing nothing. 🚂
        private static string SpeedText(float speed, float nominalSpeed)
        {
            if (nominalSpeed <= 0f) return $"{speed:F2}";

            return $"{speed:F2}  ({speed / nominalSpeed * 100f:F0}%)";
        }

        private static string TerminalRole()
        {
            if (NetworkManager.Singleton == null) return "NO LINK";
            return NetworkManager.Singleton.IsServer ? "PRIMARY" : "RELAY";
        }

        private static string ZoneText(PressureZone zone) => zone switch
        {
            PressureZone.Dead => "EXTINGUISHED",
            PressureZone.Critical => "BELOW WORKING",
            PressureZone.Overheat => "ABOVE WORKING",
            _ => "NOMINAL",
        };

        // Dead reads as absence, not alarm — the firebox is out, nothing is screaming yet.
        private static Color ZoneColour(PressureZone zone) => zone switch
        {
            PressureZone.Dead => IronMawUIPalette.HealthyFaint,
            PressureZone.Critical => IronMawUIPalette.Pulse(IronMawUIPalette.CorruptedBright),
            PressureZone.Overheat => IronMawUIPalette.Decay(0.55f),
            _ => IronMawUIPalette.Healthy,
        };
    }
}