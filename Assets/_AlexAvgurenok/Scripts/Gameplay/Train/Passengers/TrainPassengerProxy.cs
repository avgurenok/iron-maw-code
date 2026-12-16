using Avgurenok.API;
using Avgurenok.Gameplay;
using System;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;

/// <summary>
/// Corrects remote players' position while they ride the train. NetworkTransform is never
/// disabled — it keeps driving rotation (and scale) exactly as it does off-train, and only
/// the position is overwritten each LateUpdate from LocalPositionOnTrain in anchor space.
/// </summary>
[RequireComponent(typeof(TrainPassenger))]
[RequireComponent(typeof(NetworkTransform))]
public class TrainPassengerProxy : NetworkBehaviour
{
    [Header("References")]
    [SerializeField] private TrainAnchorRegistry _anchorRegistry;

    [Header("On-Train Smoothing")]
    [Tooltip("SmoothDamp time in seconds. 0.05–0.12 typical: lower = snappier, higher = laggier.")]
    [SerializeField] private float _onTrainSmoothTime = 0.08f;

    [Header("Disembark Transition")]
    [Tooltip("Blend from the anchor-driven pose to NT's world pose (sec). NT lags ~2 ticks.")]
    [SerializeField] private float _disembarkBlendDuration = 0.3f;

    private TrainPassenger _passenger;
    private Transform _anchor;

    private Vector3 _smoothedLocalPosition;
    private Vector3 _smoothVelocity;

    // 🛡️ Continuity guard for board / anchor-hop transitions. We never assume WHICH
    // NetworkVariable callback (IsOnTrain vs CurrentAnchorId) fires first — NGO applies them
    // sorted by field name, not by write order. Each callback only stashes the last known-good
    // WORLD pose; the anchor-space re-seed happens in LateUpdate once both have settled.
    private bool _needsSeed;
    private Vector3 _pendingSeedWorldPosition;
    private Vector3 _pendingSeedWorldVelocity;

    private float _disembarkTimer;
    private Vector3 _disembarkStartPosition;

    private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
    private IDisposable _subscription;

    private void Awake() => _passenger = GetComponent<TrainPassenger>();

    public override void OnNetworkSpawn()
    {
        _subscription = _registry.Value.Slot<TrainAnchorRegistry>().Bind(registry =>
        {
            _anchorRegistry = registry;
            return () => _anchorRegistry = null;
        });

        _passenger.IsOnTrain.OnValueChanged += OnBoardingChanged;
        _passenger.CurrentAnchorId.OnValueChanged += OnAnchorIdChanged;

        if (IsOwner) return;

        // Late joiners land here with every variable already delivered by the spawn payload.
        _smoothedLocalPosition = _passenger.LocalPositionOnTrain.Value;
        if (_passenger.IsOnTrain.Value)
            _anchor = ResolveAnchor(_passenger.CurrentAnchorId.Value);
    }

    public override void OnNetworkDespawn()
    {
        _passenger.IsOnTrain.OnValueChanged -= OnBoardingChanged;
        _passenger.CurrentAnchorId.OnValueChanged -= OnAnchorIdChanged;

        _subscription?.Dispose();
        _subscription = null;
    }

    private Transform ResolveAnchor(byte anchorId) => _anchorRegistry != null ? _anchorRegistry.Resolve(anchorId) : null;

    // LateUpdate: after NT's own Update (which already applied rotation this frame) AND after
    // every NetworkVariable callback has fired — the one safe place to consume cross-variable state.
    private void LateUpdate()
    {
        if (!IsSpawned || IsOwner) return;

        if (_passenger.IsOnTrain.Value)
            TickOnTrain();
        else if (_disembarkTimer > 0f)
            TickDisembarkBlend();
    }

    private void TickOnTrain()
    {
        if (_anchor == null)
            _anchor = ResolveAnchor(_passenger.CurrentAnchorId.Value);
        if (_anchor == null) return; // registry not built yet — leave NT's pose alone

        if (_needsSeed) SeedAgainstCurrentAnchor();

        _smoothedLocalPosition = Vector3.SmoothDamp(
            _smoothedLocalPosition,
            _passenger.LocalPositionOnTrain.Value,
            ref _smoothVelocity,
            Mathf.Max(0.0001f, _onTrainSmoothTime));

        transform.position = _anchor.TransformPoint(_smoothedLocalPosition);
    }

    /// <summary>
    /// Re-expresses the stashed WORLD position in the (now confirmed) anchor's local space.
    /// No teleport: this frame renders at the exact same world point as the last one, just
    /// measured against a different parent. Velocity rides along so smoothing keeps momentum.
    /// </summary>
    private void SeedAgainstCurrentAnchor()
    {
        _smoothedLocalPosition = _anchor.InverseTransformPoint(_pendingSeedWorldPosition);
        _smoothVelocity = _anchor.InverseTransformDirection(_pendingSeedWorldVelocity);
        _needsSeed = false;
    }

    // NT already wrote its own world position this frame; ease from the last anchor-driven
    // pose into it instead of popping the ~1 m of interpolation lag in a single frame.
    private void TickDisembarkBlend()
    {
        _disembarkTimer -= Time.deltaTime;

        Vector3 target = transform.position;
        float t = Mathf.SmoothStep(0f, 1f, 1f - Mathf.Clamp01(_disembarkTimer / _disembarkBlendDuration));

        transform.position = Vector3.Lerp(_disembarkStartPosition, target, t);
    }

    /// <summary>Assign TrainAnchorRegistry if the train spawns at runtime.</summary>
    public void SetAnchorRegistry(TrainAnchorRegistry registry) => _anchorRegistry = registry;

    private void OnBoardingChanged(bool _, bool isOnTrain)
    {
        if (isOnTrain) HandleBoarded();
        else HandleDisembarked();
    }

    /// <summary>
    /// Does NOT touch _anchor — CurrentAnchorId's callback usually fires BEFORE this one, and
    /// this class deliberately works either way. Just stash the current WORLD position (still
    /// NT-valid at this exact moment) so TickOnTrain() can seed once both have settled.
    /// </summary>
    private void HandleBoarded()
    {
        if (IsOwner) return;

        _disembarkTimer = 0f;

        if (_needsSeed) return; // OnAnchorIdChanged already stashed a better, older-anchor pose

        _pendingSeedWorldPosition = transform.position;
        _pendingSeedWorldVelocity = Vector3.zero;
        _needsSeed = true;
    }

    private void HandleDisembarked()
    {
        if (IsOwner) return;

        _disembarkStartPosition = transform.position;
        _disembarkTimer = _disembarkBlendDuration;

        _anchor = null;
        _needsSeed = false;
    }

    /// <summary>
    /// Fires on board (old anchor null), mid-ride car↔coupling hop (old anchor valid), or
    /// disembark (new id == NoAnchor). Capturing the WORLD pose under the OLD anchor BEFORE
    /// swapping is what makes a hop seamless — the same world point is re-expressed against a
    /// different parent, instead of the old local vector being misread in the new anchor's space.
    /// </summary>
    private void OnAnchorIdChanged(byte _, byte newAnchorId)
    {
        if (IsOwner) return;

        if (newAnchorId == TrainAnchorRegistry.NoAnchor)
        {
            _anchor = null;
            return;
        }

        if (_anchor != null)
        {
            _pendingSeedWorldPosition = _anchor.TransformPoint(_smoothedLocalPosition);
            _pendingSeedWorldVelocity = _anchor.TransformDirection(_smoothVelocity);
        }
        else
        {
            // Boarding from the ground — transform.position is NT's, and still valid.
            _pendingSeedWorldPosition = transform.position;
            _pendingSeedWorldVelocity = Vector3.zero;
        }

        _needsSeed = true;
        _anchor = ResolveAnchor(newAnchorId);
    }
}