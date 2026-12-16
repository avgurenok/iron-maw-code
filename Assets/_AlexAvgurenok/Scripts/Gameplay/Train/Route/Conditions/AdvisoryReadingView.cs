using System;
using Avgurenok.API;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Local full-view reading of a pinned sheet (the Route Advisory board): the print raised in front of the eye on the
    /// unlit reading material, filling the same share of the view as a held fax sheet. Walking is locked while it is
    /// open; LMB, RMB, Esc or E on the sheet put it down, and so does turning away or being moved off the spot.
    /// </summary>
    public sealed partial class AdvisoryReadingView : MonoBehaviour
    {
        private static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
        private const float RaiseSeconds = 0.14f;
        private const float MaxDrift = 0.8f;
        private const float MaxTurnDegrees = 70f;

        private readonly Lazy<IInputReadService> _input = new(() => ServiceLocator.Resolve<IInputReadService>());
        private Transform _eye;
        private Transform _quad;
        private Material _material;
        private PlayerController _controller;
        private bool _lockedMove;
        private Vector3 _openedAt;
        private Vector3 _openedForward;
        private float _distance;
        private float _raise;
        private object _source;
        private bool _closed;

        /// <summary>The open view of the local player, if any.</summary>
        [AutoStaticsCleanup] public static AdvisoryReadingView Current { get; private set; }

        /// <summary>Opens (or replaces) the local reading view. <paramref name="source"/> identifies the sheet (toggle).</summary>
        public static void Open(object source, Texture texture, Material readingMaterial, Vector2 sheetSize, float screenFill)
        {
            if (Current != null)
            {
                bool same = ReferenceEquals(Current._source, source);
                Current.Close();
                if (same) return; // E / LMB on the sheet being read puts it down
            }
            PlayerComponentsContainer player = LocalPlayer();
            Camera eye = player != null && player.CameraController != null ? player.CameraController.Camera : null;
            if (eye == null || readingMaterial == null || texture == null) return;

            var go = new GameObject("[AdvisoryReadingView]");
            var view = go.AddComponent<AdvisoryReadingView>();
            view.Build(source, eye, player, texture, readingMaterial, sheetSize, screenFill);
            view.PlayCue(AudioTuningSO.Instance.LegConditions.readSheet);
        }

        public static void CloseCurrent()
        {
            if (Current != null) Current.Close();
        }

        /// <summary>Puts the view down only if it shows <paramref name="source"/>.</summary>
        public static void CloseIfSource(object source)
        {
            if (Current != null && ReferenceEquals(Current._source, source)) Current.Close();
        }

        private static PlayerComponentsContainer LocalPlayer()
        {
            if (!ServiceLocator.TryResolve(out IRuntimeRegistry registry)) return null;
            foreach (PlayerComponentsContainer p in registry.GetAll<PlayerComponentsContainer>())
                if (p != null && p.IsSpawned && p.IsOwner && p.IsLocalPlayer) return p;
            return null;
        }

        private void Build(object source, Camera eye, PlayerComponentsContainer player, Texture texture, Material readingMaterial,
            Vector2 sheetSize, float screenFill)
        {
            _source = source;
            _eye = eye.transform;
            _controller = player.PlayerController;
            _openedAt = player.Root.position;
            _openedForward = Vector3.ProjectOnPlane(_eye.forward, Vector3.up).normalized;

            float tanHalfFov = Mathf.Tan(eye.fieldOfView * 0.5f * Mathf.Deg2Rad);
            _distance = Mathf.Max(eye.nearClipPlane * 1.5f, sheetSize.y / (2f * tanHalfFov * Mathf.Max(0.2f, screenFill)));

            GameObject quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            Destroy(quad.GetComponent<Collider>());
            quad.name = "Sheet";
            quad.layer = eye.gameObject.layer;
            _quad = quad.transform;
            _quad.SetParent(transform, false);
            _quad.localScale = new Vector3(sheetSize.x, sheetSize.y, 1f);
            _material = new Material(readingMaterial) { name = $"{readingMaterial.name} (board)" };
            _material.SetTexture(BaseMapId, texture);
            var renderer = quad.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = _material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;

            transform.SetParent(_eye, false);
            Place(0f);

            if (_controller != null && !_controller.LocalMoveLock)
            {
                _controller.LocalMoveLock = true;
                _lockedMove = true;
            }
            _input.Value.OnPlayerUseItem += Close;
            _input.Value.OnPlayerAltUseItem += Close;
            _input.Value.OnPlayerCancel += Close;
            Current = this;
            PointerCapture.ReadingOpen = true;
        }

        private void Place(float raise)
        {
            float t = Mathf.SmoothStep(0f, 1f, raise);
            transform.localPosition = new Vector3(0f, Mathf.Lerp(-_distance * 0.6f, 0f, t), _distance);
            transform.localRotation = Quaternion.Euler(Mathf.Lerp(25f, 0f, t), 0f, 0f);
        }

        private void LateUpdate()
        {
            if (_eye == null)
            {
                Close();
                return;
            }
            _raise = Mathf.MoveTowards(_raise, 1f, Time.deltaTime / RaiseSeconds);
            Place(_raise);

            // Pushed off the spot (train, other players) or turned well away: the sheet goes down.
            Vector3 forward = Vector3.ProjectOnPlane(_eye.forward, Vector3.up);
            PlayerComponentsContainer player = _controller != null ? PlayerComponentsContainer.Of(_controller) : null;
            bool drifted = player != null && (player.Root.position - _openedAt).sqrMagnitude > MaxDrift * MaxDrift;
            bool turned = forward.sqrMagnitude > 1e-4f && Vector3.Angle(forward, _openedForward) > MaxTurnDegrees;
            bool dead = player != null && player.Health != null && player.Health.IsDead;
            if (drifted || turned || dead) Close();
        }

        private void PlayCue(SfxCue cue)
        {
            if (!cue.IsSet || _eye == null || !ServiceLocator.TryResolve(out IAudioWriteService audio)) return;
            audio.PlaySFX(cue.sfx, _eye.position, cue.tune.volume, cue.tune.Rolloff());
        }

        public void Close()
        {
            if (this == null) return;
            if (!_closed)
            {
                _closed = true;
                PlayCue(AudioTuningSO.Instance.LegConditions.putDownSheet);
            }
            if (Current == this)
            {
                Current = null;
                PointerCapture.ReadingOpen = false;
            }
            if (ServiceLocator.TryResolve(out IInputReadService input))
            {
                input.OnPlayerUseItem -= Close;
                input.OnPlayerAltUseItem -= Close;
                input.OnPlayerCancel -= Close;
            }
            if (_lockedMove && _controller != null) _controller.LocalMoveLock = false;
            _lockedMove = false;
            Destroy(gameObject);
        }

        private void OnDestroy()
        {
            if (_material != null) Destroy(_material);
            if (Current == this)
            {
                Current = null;
                PointerCapture.ReadingOpen = false;
            }
            if (_lockedMove && _controller != null) _controller.LocalMoveLock = false;
        }
    }
}
