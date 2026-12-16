using Avgurenok.API;
using Unity.Scripting.LifecycleManagement;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace Avgurenok.Gameplay
{
    /// <summary>Tuning for the third-person view shown right after the local player's death.</summary>
    [Serializable]
    public class DeathViewSettings
    {
        [Tooltip("Seconds the view lives; the death fade ends exactly when it does.")]
        [Min(0.1f)] public float Lifetime = 1f;
        [Tooltip("Camera height above the corpse center (m).")]
        [Min(0f)] public float Height = 2.4f;
        [Tooltip("Horizontal distance from the corpse center (m), behind and to the right of the last look direction.")]
        [Min(0f)] public float SideDistance = 1.6f;
        [Tooltip("Angle off straight behind (deg): 0 = directly behind, 90 = fully to the right.")]
        [Range(0f, 90f)] public float SideAngle = 40f;
        [Tooltip("Fixed horizontal FOV at 16:9: gameplay FOV deltas (run, adrenalin, void) are not inherited.")]
        [Range(60f, 120f)] public float FieldOfView = 100f;
        [Tooltip("Geometry that pulls the camera toward the corpse. Default|Water|Train|Railroad|POI; players, items and creatures never block.")]
        public LayerMask ObstacleMask = (1 << 0) | (1 << 4) | (1 << 8) | (1 << 13) | (1 << 14);
        [Tooltip("Probe radius (m): keeps the near plane out of walls.")]
        [Min(0.01f)] public float ProbeRadius = 0.15f;
        [Tooltip("Closest the camera gets to the corpse center when blocked (m); a clear view wins over the distance.")]
        [Min(0f)] public float MinDistance = 0.15f;
        [Tooltip("Body center height above the feet, used until the corpse arrives over the network (m).")]
        [Min(0f)] public float FallbackCenterHeight = 0.6f;
        [Tooltip("The own corpse is searched within this radius of the death spot (m); a monster may fling it far.")]
        [Min(1f)] public float CorpseSearchRadius = 15f;
    }

    /// <summary>
    /// Local-only third-person look at the own corpse right after death, so the player sees what happened.
    /// A clone of the player camera (same RT binding, renderer, volumes, dither), with its own AudioListener; the
    /// player camera and listener are switched off meanwhile and restored on destroy, and the HUD canvas is lent to it. Follows the corpse center
    /// without turning with it and always looks straight at it; a sphere sweep and rays both ways along the
    /// corpse→camera line pull it in front of obstacles.
    /// Gameplay screen FX (void dread, frost, stun, warmth grading) check <see cref="IsActive"/> and stay silent.
    /// Always destroyed, never pooled: unscaled timer in Update, engine Destroy(t) as a backup, Stop on revive and
    /// on player despawn, and self-destruction once the player camera is gone.
    /// </summary>
    public sealed class PlayerDeathCamera : MonoBehaviour
    {
        private const float MinLookDistance = 0.05f;

        [NoAutoStaticsCleanup]
        private static PlayerDeathCamera _current;

        /// <summary>True while the death view is on screen: gameplay screen FX must stay off.</summary>
        public static bool IsActive => _current != null;

        private readonly RaycastHit[] _hits = new RaycastHit[16];
        private readonly HashSet<PlayerCorpse> _preexistingCorpses = new();

        private DeathViewSettings _settings;
        private Camera _playerCamera;
        private AudioListener _playerListener;
        private bool _disabledPlayerCamera;
        private bool _disabledPlayerListener;
        private HudCanvas _borrowedHud;
        private ulong _clientId;
        private Vector3 _deathCenter;
        private Vector3 _offsetDirection;
        private float _offsetDistance;
        private float _endTime;
        private PlayerCorpse _corpse;
        private Transform _corpseCenter;

        /// <summary>
        /// Starts the view; replaces a running one. False when there is nothing to show it with. Never throws: the death
        /// handler that calls it must still fade the screen and drop the items.
        /// </summary>
        public static bool Play(Camera playerCamera, AudioListener playerListener, ulong clientId,
            Vector3 deathCenter, Vector3 lookForward, DeathViewSettings settings)
        {
            Stop();
            if (playerCamera == null || settings == null || !playerCamera.isActiveAndEnabled) return false;
            try
            {
                Begin(playerCamera, playerListener, clientId, deathCenter, lookForward, settings);
                return true;
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
                Stop();
                return false;
            }
        }

        private static void Begin(Camera playerCamera, AudioListener playerListener, ulong clientId,
            Vector3 deathCenter, Vector3 lookForward, DeathViewSettings settings)
        {

            Vector3 flatForward = Vector3.ProjectOnPlane(lookForward, Vector3.up);
            if (flatForward.sqrMagnitude < 0.0001f) flatForward = Vector3.forward;
            Vector3 side = Quaternion.AngleAxis(settings.SideAngle, Vector3.up) * -flatForward.normalized;
            Vector3 offset = side * settings.SideDistance + Vector3.up * settings.Height;
            if (offset.sqrMagnitude < 0.01f) offset = Vector3.up;

            GameObject go = CloneBareCamera(playerCamera.gameObject);
            go.transform.SetPositionAndRotation(deathCenter + offset, Quaternion.identity);
            var view = go.AddComponent<PlayerDeathCamera>();
            _current = view; // from here on a failure is cleaned up by Stop
            view._settings = settings;
            view._playerCamera = playerCamera;
            view._playerListener = playerListener;
            view._clientId = clientId;
            view._deathCenter = deathCenter;
            WorldOrigin.Subscribe(view, delta => view._deathCenter += delta); // camera root itself moves with the scene
            view._offsetDirection = offset.normalized;
            view._offsetDistance = offset.magnitude;
            view._endTime = Time.unscaledTime + settings.Lifetime;
            foreach (PlayerCorpse corpse in FindObjectsByType<PlayerCorpse>(FindObjectsInactive.Exclude))
                view._preexistingCorpses.Add(corpse);

            Camera camera = go.GetComponent<Camera>();
            camera.fieldOfView = CameraFov.ToCameraVertical(camera, settings.FieldOfView);
            camera.enabled = true;
            if (go.TryGetComponent(out AudioListener listener)) listener.enabled = true;

            view._disabledPlayerCamera = true;
            playerCamera.enabled = false;
            // The HUD canvas (death fade, heart) renders through the active camera; the player camera is off now.
            if (HudCanvas.TryFind(playerCamera, out HudCanvas hud))
            {
                hud.SetCamera(camera);
                view._borrowedHud = hud;
            }
            if (playerListener != null && playerListener.enabled)
            {
                view._disabledPlayerListener = true;
                playerListener.enabled = false;
            }

            // Backup for a stalled Update (disabled component): fires on scaled time, so it is not the main timer.
            Destroy(go, settings.Lifetime + 1f);
            view.Follow();
        }

        /// <summary>
        /// A clone, not a new camera: inherits the culling mask, URP data and RT binding (RetroCameraBinder). Built under an
        /// inactive parent, so runtime children (hold indicator canvas, viewmodels, held items with NetworkObjects) and any
        /// other components are stripped before anything on the clone wakes up.
        /// </summary>
        private static GameObject CloneBareCamera(GameObject source)
        {
            var holder = new GameObject("[DeathCameraHolder]");
            holder.SetActive(false);
            try
            {
                GameObject go = Instantiate(source, holder.transform);
                for (int i = go.transform.childCount - 1; i >= 0; i--)
                    DestroyImmediate(go.transform.GetChild(i).gameObject);
                // Reverse order: later components may require earlier ones.
                Component[] components = go.GetComponents<Component>();
                for (int i = components.Length - 1; i >= 0; i--)
                    if (!IsKeptComponent(components[i])) DestroyImmediate(components[i]);

                go.name = "[DeathCamera]";
                go.tag = "Untagged";
                go.transform.SetParent(null, false);
                return go;
            }
            finally
            {
                Destroy(holder);
            }
        }

        private static bool IsKeptComponent(Component component) =>
            component is Transform or Camera or AudioListener or UniversalAdditionalCameraData or RetroCameraBinder or SphericalFarClip;

        /// <summary>Ends the running view at once and gives the screen back to the player camera.</summary>
        public static void Stop()
        {
            if (_current == null) return;
            PlayerDeathCamera view = _current;
            _current = null;
            view.RestorePlayerCamera();
            Destroy(view.gameObject);
        }

        /// <summary>Stops the view only if it was cloned from this player camera.</summary>
        public static void StopFor(Camera playerCamera)
        {
            if (_current != null && _current._playerCamera == playerCamera) Stop();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => _current = null;

        // The lifetime check lives apart from LateUpdate, so a throwing follow step can't keep the view alive.
        private void Update()
        {
            if (_current != this || _playerCamera == null || Time.unscaledTime >= _endTime) Stop(this);
        }

        private void LateUpdate()
        {
            if (_current == this) Follow();
        }

        private void OnDestroy()
        {
            RestorePlayerCamera();
            if (_current == this) _current = null;
        }

        private static void Stop(PlayerDeathCamera view)
        {
            if (_current == view) Stop();
            else
            {
                view.RestorePlayerCamera();
                Destroy(view.gameObject);
            }
        }

        private void RestorePlayerCamera()
        {
            if (_disabledPlayerCamera && _playerCamera != null)
            {
                _playerCamera.enabled = true;
                // On a plain Destroy our binder unregisters while the player camera is still off, which drops the
                // pixel RT until the next poll; rebind now.
                if (ServiceLocator.TryResolve(out IRenderResolutionWriteService resolution)) resolution.Refresh();
            }
            if (_disabledPlayerListener && _playerListener != null) _playerListener.enabled = true;
            if (_borrowedHud != null) _borrowedHud.SetCamera(null);
            _borrowedHud = null;
            _disabledPlayerCamera = false;
            _disabledPlayerListener = false;
        }

        private void Follow()
        {
            Vector3 center = ResolveCenter();
            Vector3 direction = _offsetDirection;
            float maxDistance = _offsetDistance;
            float distance = maxDistance;

            // Hits at distance 0 overlap the start (the floor under the corpse); the rays below cover those.
            int count = Physics.SphereCastNonAlloc(center, _settings.ProbeRadius, direction, _hits,
                maxDistance, _settings.ObstacleMask, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                if (_hits[i].distance <= 0f || IsOwnCorpse(_hits[i].collider)) continue;
                distance = Mathf.Min(distance, _hits[i].distance);
            }

            count = Physics.RaycastNonAlloc(center, direction, _hits, maxDistance, _settings.ObstacleMask,
                QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                if (IsOwnCorpse(_hits[i].collider)) continue;
                distance = Mathf.Min(distance, _hits[i].distance - _settings.ProbeRadius);
            }

            // Back from the camera: catches surfaces the probe started inside of (corpse under an overhang).
            count = Physics.RaycastNonAlloc(center + direction * maxDistance, -direction, _hits, maxDistance,
                _settings.ObstacleMask, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                if (IsOwnCorpse(_hits[i].collider)) continue;
                distance = Mathf.Min(distance, maxDistance - _hits[i].distance - _settings.ProbeRadius);
            }

            distance = Mathf.Max(distance, Mathf.Min(_settings.MinDistance, maxDistance), MinLookDistance);
            Vector3 position = center + direction * distance;
            transform.SetPositionAndRotation(position, Quaternion.LookRotation(center - position, Vector3.up));
        }

        private bool IsOwnCorpse(Collider collider) =>
            _corpse != null && collider.transform.IsChildOf(_corpse.transform);

        // The corpse spawns over the network and may land a frame after OnDied; until then, the death spot.
        private Vector3 ResolveCenter()
        {
            if (_corpseCenter != null) return _corpseCenter.position;
            if (_corpse != null) return _corpse.transform.position;

            float best = _settings.CorpseSearchRadius * _settings.CorpseSearchRadius;
            foreach (PlayerCorpse corpse in FindObjectsByType<PlayerCorpse>(FindObjectsInactive.Exclude))
            {
                if (_preexistingCorpses.Contains(corpse)) continue;
                if (!corpse.IsSpawned || corpse.DeadClientId != _clientId) continue;
                float sqr = (corpse.transform.position - _deathCenter).sqrMagnitude;
                if (sqr > best) continue;
                best = sqr;
                _corpse = corpse;
            }

            if (_corpse == null) return _deathCenter;
            _corpseCenter = _corpse.CenterBone;
            return _corpseCenter != null ? _corpseCenter.position : _corpse.transform.position;
        }
    }
}
