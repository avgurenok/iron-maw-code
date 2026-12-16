using System.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Keeps flashlight beams from shadowing the bodies and held items of players.
    /// Shadow casters pass a light's layer test when they share ANY bit with it, so gear must not carry the Default bit
    /// the world has: carried gear lives on the CarriedGear bit alone, the flashlight shadows Default only, and every
    /// ordinary light also lights CarriedGear (<see cref="Sweeper"/>) so gear is still lit and shadowed by the rest.
    /// </summary>
    public static class CarriedGearShadows
    {
        public const string LayerName = "CarriedGear";
        private const uint DefaultBit = 1u;

        public static void TagRenderers(Renderer[] renderers, bool tagged = true)
        {
            if (!TryGetBit(out uint bit)) return;

            foreach (Renderer r in renderers)
            {
                if (r == null) continue;
                r.renderingLayerMask = tagged
                    ? (r.renderingLayerMask & ~DefaultBit) | bit
                    : (r.renderingLayerMask & ~bit) | DefaultBit;
            }
        }

        /// <summary>Flashlight: lights gear, but its shadows come from Default-layer casters only (never carried gear).</summary>
        public static void ExcludeFromShadows(Light light)
        {
            if (light == null || !TryGetBit(out uint bit)) return;

            UniversalAdditionalLightData data = light.GetUniversalAdditionalLightData();
            data.renderingLayers |= bit;
            data.customShadowLayers = true;
            data.shadowRenderingLayers = DefaultBit;
        }

        /// <summary>Lights every exterior light (Default bit) also affect carried gear. Cabin lamps (no Default bit) are skipped.</summary>
        internal static void AllowGearLighting(Light light)
        {
            if (!TryGetBit(out uint bit)) return;

            UniversalAdditionalLightData data = light.GetUniversalAdditionalLightData();
            uint layers = data.renderingLayers;
            if ((layers & DefaultBit) == 0 || (layers & bit) != 0) return;

            data.renderingLayers = layers | bit;
        }

        private static bool TryGetBit(out uint bit)
        {
            bit = RenderingLayerMask.GetMask(LayerName);
            if (bit != 0) return true;
            Debug.LogError($"[CarriedGearShadows] Rendering layer '{LayerName}' is missing (Project Settings > Tags and Layers).");
            return false;
        }

        /// <summary>Periodic sweep: lights come from many prefabs and runtime spawns, so none is wired by hand.</summary>
        private sealed class Sweeper : MonoBehaviour
        {
            private const float IntervalSeconds = 1f;

            private IEnumerator Start()
            {
                var wait = new WaitForSeconds(IntervalSeconds);
                while (true)
                {
                    foreach (Light l in FindObjectsByType<Light>())
                        if (l != null) AllowGearLighting(l);
                    yield return wait;
                }
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void CreateSweeper()
        {
            var go = new GameObject("CarriedGearLightSweeper") { hideFlags = HideFlags.HideAndDontSave };
            Object.DontDestroyOnLoad(go);
            go.AddComponent<Sweeper>();
        }
    }
}
