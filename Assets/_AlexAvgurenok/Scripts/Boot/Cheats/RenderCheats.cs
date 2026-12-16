using Avgurenok.Gameplay;
using UnityEngine;

namespace Avgurenok.Boot.Cheats
{
    /// <summary>
    /// Local render debug: "bright picture" (fixed exposure, no volumetric/distant fog) plus a white test lamp that is the
    /// flashlight's own beam (same Light settings, same camera-rigid ear-mount anchor, same pose), so screenshots in the dark
    /// are readable. Works on clients too (local only, nothing is synced).
    /// </summary>
    public class RenderCheats : CheatModule
    {
        public override string Title => "Render";

        // Flashlight.prefab (Light under Mesh): net pose relative to the item root, used when no Flashlight is alive to copy from.
        private static readonly Vector3 FallbackLocalPosition = new(0f, -0.030f, 1.661f);
        private const float FallbackIntensity = 1500f, FallbackRange = 55f, FallbackSpotAngle = 100f, FallbackInnerAngle = 40f;

        private Light _lamp;

        public bool Bright => BrightPicture.Enabled;
        public bool LampOn => _lamp != null;

        public void SetBright(bool on)
        {
            if (!Gate(nameof(SetBright), requireServer: false)) return;
            BrightPicture.Enabled = on;
            SetLamp(on);
            Log($"Bright picture {(on ? "ON" : "off")}");
        }

        /// <summary>White copy of the flashlight beam on the ear-mount anchor; off destroys it. Local player only.</summary>
        public void SetLamp(bool on)
        {
            if (!Gate(nameof(SetLamp), requireServer: false)) return;
            if (!on)
            {
                if (_lamp != null) Object.Destroy(_lamp.gameObject);
                _lamp = null;
                return;
            }
            if (_lamp != null) return;
            if (!TryLocalPlayer(nameof(SetLamp), out PlayerComponentsContainer player)) return;
            Transform anchor = player.HeldItems != null ? player.HeldItems.EarMountAnchor : null;
            if (anchor == null) { Refuse(nameof(SetLamp), "player has no ear-mount anchor."); return; }

            // Copy the look and pose of a live flashlight when there is one, else the prefab's numbers.
            Light source = null;
            Vector3 localPosition = FallbackLocalPosition;
            Quaternion localRotation = Quaternion.identity;
            foreach (Flashlight f in Object.FindObjectsByType<Flashlight>())
            {
                if (f.SpotLight == null) continue;
                source = f.SpotLight;
                localPosition = f.transform.InverseTransformPoint(source.transform.position);
                localRotation = Quaternion.Inverse(f.transform.rotation) * source.transform.rotation;
                break;
            }

            var go = new GameObject("CheatLamp_Local");
            go.transform.SetParent(anchor, false);
            go.transform.SetLocalPositionAndRotation(localPosition, localRotation);
            _lamp = go.AddComponent<Light>();
            _lamp.type = LightType.Spot;
            _lamp.intensity = source != null ? source.intensity : FallbackIntensity;
            _lamp.range = source != null ? source.range : FallbackRange;
            _lamp.spotAngle = source != null ? source.spotAngle : FallbackSpotAngle;
            _lamp.innerSpotAngle = source != null ? source.innerSpotAngle : FallbackInnerAngle;
            _lamp.cookie = source != null ? source.cookie : null;
            _lamp.renderMode = LightRenderMode.ForcePixel;
            _lamp.shadows = LightShadows.None; // cheap, and no self-shadowing by the train or the hand
            _lamp.color = Color.white;
            _lamp.cullingMask = ~0;
            Log($"Cheat lamp on {anchor.name} (copied from {(source != null ? "a live flashlight" : "prefab constants")})");
        }

        public override string Status()
        {
            if (!BrightPicture.Enabled && _lamp == null) return string.Empty;
            return $"bright={(BrightPicture.Enabled ? "on" : "off")} lamp={(_lamp != null ? "on" : "off")}";
        }

        public override void RegisterCommands(CheatConsole console)
        {
            Command(console, "bright", "[0|1]", "bright picture: post-exposure pinned, fog volume off, white flashlight-beam lamp on the camera (no arg = toggle)",
                a => { SetBright(a.Count > 0 ? a.Float(0, 1f) > 0.5f : !BrightPicture.Enabled); return null; });
            Command(console, "lamp", "[0|1]", "only the white flashlight-beam lamp on the camera (no arg = toggle)",
                a => { SetLamp(a.Count > 0 ? a.Float(0, 1f) > 0.5f : _lamp == null); return null; });
            Command(console, "ink", "[0|1]", "cartoon ink edges on the world (InkEdgesRendererFeature); no arg = toggle",
                a => { InkEdgesDebug.Disabled = a.Count > 0 ? a.Float(0, 1f) < 0.5f : !InkEdgesDebug.Disabled; return $"ink={(InkEdgesDebug.Disabled ? "off" : "on")}"; });
            Command(console, "safeev", "[ev]", "Safe-zone exposure lift (SafeZoneExposureFX): sets a live EV override; no arg = print current delta and distance",
                a =>
                {
                    if (a.Count > 0) SafeZoneExposureFX.EvOverride = a.Float(0);
                    SafeZoneExposureFX fx = SafeZoneExposureFX.Local;
                    return fx == null ? "safeev: no local SafeZoneExposureFX"
                        : $"safeev delta={fx.ExposureEvDelta:F3} dist={fx.LastDistance:F1} override={(SafeZoneExposureFX.EvOverride.HasValue ? SafeZoneExposureFX.EvOverride.Value.ToString("F2") : "none")}";
                });
            Command(console, "inkset", "<" + InkEdgesDebug.Names + "|reset> [value]", "live override of an ink edges parameter (reset = all back to Web_Renderer values)",
                a =>
                {
                    string name = a.String(0, "");
                    if (name == "reset") { InkEdgesDebug.Reset(); return "ink overrides cleared"; }
                    return InkEdgesDebug.Set(name, a.Float(1)) ? $"ink {name}={a.Float(1)}" : "REFUSED: unknown parameter (" + InkEdgesDebug.Names + ")";
                });
        }
    }
}
