using System;
using Avgurenok.API;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The local player's one in-game canvas: HUD and screen effects (frost, pain, stun, dips, death fade). Screen Space -
    /// Camera on the player camera, so it is part of the 270p frame (1 canvas unit = 1 RetroGrid pixel). It lives on the
    /// HUD layer: Web_Renderer's own passes skip it and HudRendererFeature draws it after post-processing and the pixel
    /// vignette, right before the dither (AfterPostOrder). Each element is a nested canvas with its own order
    /// (<see cref="HudOrder"/>): screen effects below 0, HUD above. No GraphicRaycaster: the RT kills raycasts anyway.
    /// The plane sits <see cref="PlaneDistance"/> out, not at the near clip: the eye is kilometers from the origin and
    /// shaking, and at 0.1 m float precision jittered the vertices by a pixel every frame.
    /// Created on first use by <see cref="For"/>; the death view borrows it (<see cref="SetCamera"/>).
    /// Menus, pause and the mic icon stay Screen Space - Overlay on purpose (cursor input, above the pause sheet).
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class HudCanvas : MonoBehaviour, IRuntimable
    {
        public const string LayerName = "HUD";
        public const float PlaneDistance = 2f;

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private Canvas _canvas;
        private Camera _owner;
        private CanvasGroup _hideGroup;

        /// <summary>The camera's HUD canvas, created on first use.</summary>
        public static HudCanvas For(Camera camera)
        {
            if (TryFind(camera, out HudCanvas hud)) return hud;

            int layer = LayerMask.NameToLayer(LayerName);
            if (layer < 0)
            {
                // Still visible, just graded and under the vignette, since the regular transparent pass draws it.
                Debug.LogError($"[{nameof(HudCanvas)}] No '{LayerName}' layer: run IRON MAW/Player/Setup HUD.");
                layer = 0;
            }

            var go = new GameObject("[HUD]", typeof(RectTransform)) { layer = layer };
            go.transform.SetParent(camera.transform, false);
            var canvas = go.AddComponent<Canvas>();
            canvas.pixelPerfect = true;
            var scaler = go.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = RetroGrid.ReferenceResolution;
            scaler.matchWidthOrHeight = 1f;

            hud = go.AddComponent<HudCanvas>();
            hud._canvas = canvas;
            hud._owner = camera;
            hud.SetCamera(camera);
            return hud;
        }

        /// <summary>The local player's HUD canvas (only the local owner builds one), for callers without a camera.</summary>
        public static bool TryGetLocal(out HudCanvas hud)
        {
            hud = null;
            return ServiceLocator.TryResolve(out IRuntimeRegistry registry) && registry.TryGetFirst(out hud);
        }

        /// <summary>The HUD canvas of <paramref name="camera"/> if it has one; never creates it.</summary>
        public static bool TryFind(Camera camera, out HudCanvas hud)
        {
            hud = null;
            if (camera == null) return false;
            Transform parent = camera.transform;
            for (int i = 0; i < parent.childCount; i++)
                if (parent.GetChild(i).TryGetComponent(out hud)) return true;
            return false;
        }

        /// <summary>A full-screen nested canvas at <paramref name="sortingOrder"/> (see <see cref="HudOrder"/>).</summary>
        public static RectTransform CreateLayer(Camera camera, string name, int sortingOrder, bool pixelPerfect = true) =>
            For(camera).CreateLayer(name, sortingOrder, pixelPerfect);

        public RectTransform CreateLayer(string name, int sortingOrder, bool pixelPerfect = true)
        {
            var go = new GameObject(name, typeof(RectTransform)) { layer = gameObject.layer };
            go.transform.SetParent(transform, false);
            var rect = (RectTransform)go.transform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;

            // Own canvas per element: its rebuilds stay inside it, and the order is explicit.
            var canvas = go.AddComponent<Canvas>();
            canvas.overrideSorting = true;
            canvas.sortingOrder = sortingOrder;
            canvas.overridePixelPerfect = true;
            canvas.pixelPerfect = pixelPerfect;
            return rect;
        }

        /// <summary>Renders the HUD through <paramref name="camera"/> (the death view's clone); null gives it back to the owner.</summary>
        public void SetCamera(Camera camera)
        {
            if (camera == null) camera = _owner;
            _canvas.renderMode = RenderMode.ScreenSpaceCamera;
            _canvas.worldCamera = camera;
            _canvas.planeDistance = Mathf.Min(PlaneDistance, camera.farClipPlane * 0.5f);
        }

        private void OnEnable() => _registry.Value.Register(this);

        // Dev flag, live. Not Canvas.enabled: with the root off, the nested layers turn into tiny unscaled root
        // canvases. A root CanvasGroup at alpha 0 hides every nested layer; the components below keep running.
        private void LateUpdate()
        {
            DevLaunchSettingsSO dev = DevLaunchSettingsSO.Active;
            bool hide = dev != null && dev.HideHud;
            if (_hideGroup == null)
            {
                if (!hide) return;
                _hideGroup = gameObject.AddComponent<CanvasGroup>();
                _hideGroup.interactable = false;
                _hideGroup.blocksRaycasts = false;
            }
            float alpha = hide ? 0f : 1f;
            if (_hideGroup.alpha != alpha) _hideGroup.alpha = alpha;
        }

        private void OnDisable()
        {
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister(this);
        }
    }

    /// <summary>
    /// Sorting orders on <see cref="HudCanvas"/>. Screen effects stay below 0, every HUD element at 0 and above,
    /// so frost, pain, stun and fades never cover the HUD.
    /// </summary>
    public static class HudOrder
    {
        public const int HeatLoss = -1000;      // frost edges, full frost, pain (pain last)
        public const int Stun = -999;
        public const int OperatorBlink = -980;
        public const int DimPulse = -900;
        public const int DeathFade = -800;

        public const int GhostCaption = 50;     // ghost key lines: above the effects, below every other HUD
        public const int FocusDot = 98;
        public const int ThreatArc = 99;
        public const int Gauges = 100;          // health, stamina, ghost grip, hold ring
        public const int Notice = 101;
        public const int Caption = 102;
        public const int DevourAlert = 900;
    }
}
