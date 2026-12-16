using Avgurenok.API;
using System;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Hand grapple hook (Small instrument): a stainless meat hook on a line, thrown to pull loose items, carcasses and
    /// crewmates in, mostly from a moving train. A short-range, hand-held cousin of the harpoon launcher: same shot
    /// state (HarpoonShotState), rope and IHarpoonTarget dragging, but it never hurts: living creatures shed it, the
    /// owl's carcass can't be hooked.
    ///
    /// LMB hold charges the throw (crosshair ring, full after Charge Seconds), release throws. RMB, G, Tab, Esc, a
    /// switch or death cancel the charge. RMB reels in. The line keeps working in a pocket, only the input is gone.
    /// G while it is out drops the item where the hook head is (with its flight velocity).
    /// The flight/hit/reel/drag itself lives in GrappleHook.Line.cs.
    /// </summary>
    public partial class GrappleHook : HeldItemBase
    {
        // Outlined from afar: tools, hats, harpoon, adrenalin and coal only; Remnants must be searched for.
        protected override bool IsWorldMarkable => true;

        [Header("Grapple hook: throw")]
        [Tooltip("LMB hold to reach full throw strength, seconds; the ring then waits for the release.")]
        [SerializeField, Min(0.05f)] private float _chargeSeconds = 0.7f;
        [Tooltip("Throw speed at no charge and at full charge, m/s. The thrower's own velocity (train) is added.")]
        [SerializeField] private Vector2 _throwSpeed = new(5f, 14f);
        [Tooltip("Tap shorter than this is not a throw (an accidental click), seconds.")]
        [SerializeField, Min(0f)] private float _minChargeSeconds = 0.08f;

        [Header("Grapple hook: hold")]
        [Tooltip("In-hand rotation, degrees (CameraRoot space): blade down, rolled a little clockwise.")]
        [SerializeField] private Vector3 _holdEuler = new(-12f, 4f, 160f);
        [Tooltip("Rope coil, shown only while the hook lies in the world: it tells what the thing does.")]
        [SerializeField] private Renderer _ropeCoil;

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        protected override string UseHint => IsLineHome ? "HOLD LMB  THROW" : null;

        protected override string AltUseHint => IsLineHome ? null : "RMB / Q  REEL IN";

        protected override string DropHint => IsLineHome ? base.DropHint : ControlHints.LetGo;

        private bool _charging;
        private float _chargeElapsed;

        // Owner's _holdEuler (live inspector tweaks included) for observers' hand pose.
        private readonly NetworkVariable<Vector3> _netHoldEuler = new(new Vector3(-12f, 4f, 160f),
            NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

        protected override void ModifyHoldPose(ref Vector3 localPosition, ref Quaternion localRotation, ref float swayScale)
        {
            localRotation = Quaternion.Euler(IsSpawned && !IsOwner ? _netHoldEuler.Value : _holdEuler);
        }

        private void PushHoldEuler()
        {
            if (IsOwner && _netHoldEuler.Value != _holdEuler) _netHoldEuler.Value = _holdEuler;
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            // Not in Awake: it would hide HeldItemBase's private Awake. Guarded: dormancy respawns the object.
            _shiftSubscription ??= WorldOrigin.Subscribe(this, OnWorldShifted);
            SpawnLine();
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            CancelCharge();
            DespawnLine();
        }

        // No CancelCharge here: Equip() also runs when the pocket/pickup flight lands, which would kill a charge started mid-flight.
        // A pocketed item is caught by TickOwnerInput (CanThrowNow), a drop by OnUnequip.

        /// <summary>Drop (G, death scatter) or consume: a thrown line is let go, the item stays where it was put.</summary>
        protected override void OnUnequip()
        {
            CancelCharge();
            if (IsOwner) Owner_LetGo("dropped");
        }

        private void Update()
        {
            if (!IsSpawned) return;
            PushHoldEuler();
            TickLine();
            if (IsOwner) TickOwnerInput();
            if (_ropeCoil != null) _ropeCoil.enabled = !IsHeld.Value;
        }

        // ─── Owner input ─────────────────────────────────────────────────────

        protected override void OnUseInternal()
        {
            if (_charging || !IsLineHome || !CanThrowNow)
            {
                SuppressUseSoundOnce();
                return;
            }
            _charging = true;
            _chargeElapsed = 0f;
            ShowRing(0f);
        }

        public override void OnUseReleased()
        {
            if (!_charging) return;
            float charge = _chargeElapsed;
            CancelCharge();
            if (charge < _minChargeSeconds || !CanThrowNow) return;
            float k = Mathf.Clamp01(charge / _chargeSeconds);
            Owner_Throw(Mathf.Lerp(_throwSpeed.x, _throwSpeed.y, k));
            CameraShake.Local(Mathf.Lerp(CameraShake.Strength.Light, CameraShake.Strength.Medium, k), 0.35f);
            PlayUseSoundNow(); // Use Sound On Release: the whoosh belongs to the throw, not the press
        }

        public override void OnAltUse()
        {
            if (_charging)
            {
                CancelCharge();
                return;
            }
            if (IsLineHome) return;
            Owner_ReelIn("reel in (RMB / Q)");
            CameraShake.Local(CameraShake.Strength.Light, 0.35f);
        }

        private void TickOwnerInput()
        {
            if (_charging)
            {
                // Pocketed (Tab), switched, pause menu (Esc), dead holder: no throw.
                if (!CanThrowNow || !IsGamePlaying) CancelCharge();
                else
                {
                    _chargeElapsed = Mathf.Min(_chargeElapsed + Time.deltaTime, _chargeSeconds);
                    ShowRing(_chargeElapsed / _chargeSeconds);
                }
            }
        }

        private readonly Lazy<IGameStateReadService> _gameState = new(() => ServiceLocator.Resolve<IGameStateReadService>());

        // The pause menu takes the input map away: the LMB release would never arrive.
        private bool IsGamePlaying => _gameState.Value == null || _gameState.Value.CurrentState == GameState.Playing;

        private bool CanThrowNow
        {
            get
            {
                if (!IsUsableNow || IsLockedForUse) return false;
                PlayerComponentsContainer me = Holder;
                return me != null && me.Health != null && !me.Health.IsDead;
            }
        }

        private void CancelCharge()
        {
            if (!_charging) return;
            _charging = false;
            _chargeElapsed = 0f;
            ShowRing(-1f);
        }

        private void ShowRing(float progress01)
        {
            if (!IsOwner) return;
            PlayerComponentsContainer me = Holder;
            if (me != null && me.Interactor != null) me.Interactor.ShowExternalHoldProgress(progress01);
        }
    }
}
