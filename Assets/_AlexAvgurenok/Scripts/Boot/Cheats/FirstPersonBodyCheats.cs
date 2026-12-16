using Avgurenok.Gameplay;
using UnityEngine;

namespace Avgurenok.Boot.Cheats
{
    /// <summary>The owner's first-person body clone (FirstPersonBody): switch it live and tune where the neck sits. Local, so no host gate.</summary>
    public class FirstPersonBodyCheats : CheatModule
    {
        public override string Title => "FpBody";

        public override string Prefix => "fpbody";

        private static FirstPersonBody LocalBody()
        {
            PlayerComponentsContainer player = LocalPlayer();
            return player != null && player.BodyAnimator != null ? player.BodyAnimator.FirstPerson : null;
        }

        /// <summary>Creates or removes the local first-person body.</summary>
        public bool SetOn(bool on)
        {
            if (!Gate(nameof(SetOn), requireServer: false) || !TryLocalPlayer(nameof(SetOn), out PlayerComponentsContainer player)) return false;
            return player.BodyAnimator != null && player.BodyAnimator.SetFirstPersonBody(on);
        }

        public override void RegisterCommands(CheatConsole console)
        {
            Command(console, "on", "show the local first-person body", () => SetOn(true));
            Command(console, "off", "remove the local first-person body", () => SetOn(false));
            Command(console, "offset", "<back> <down> [maxShift] [crouchMaxShift]", "neck behind/below the camera (m), max vertical shift of the clone (standing, crouched)", a =>
            {
                FirstPersonBody body = LocalBody();
                if (body == null) { Refuse("offset", "no first-person body (fpbody.on)."); return null; }
                body.NeckBehind = a.Float(0, body.NeckBehind);
                body.NeckBelow = a.Float(1, body.NeckBelow);
                body.MaxVerticalShift = a.Float(2, body.MaxVerticalShift);
                body.CrouchMaxVerticalShift = a.Float(3, body.CrouchMaxVerticalShift);
                return $"back={body.NeckBehind:F3} down={body.NeckBelow:F3} maxShift={body.MaxVerticalShift:F3} crouchMaxShift={body.CrouchMaxVerticalShift:F3}";
            });
            Command(console, "look", "<maxBack> [startDeg] [endDeg] [neck on|off] [lean]", "look-down back shift (m) of the clone, the pitch range it grows over, neck collapse while looking down", a =>
            {
                FirstPersonBody body = LocalBody();
                if (body == null) { Refuse("look", "no first-person body (fpbody.on)."); return null; }
                body.LookDownBackShift = a.Float(0, body.LookDownBackShift);
                body.LookDownStart = a.Float(1, body.LookDownStart);
                body.LookDownEnd = a.Float(2, body.LookDownEnd);
                body.CollapseNeckLookingDown = a.Bool(3, body.CollapseNeckLookingDown);
                body.LookDownLean = a.Float(4, body.LookDownLean);
                return $"lookDown maxBack={body.LookDownBackShift:F3} pitch={body.LookDownStart:F0}..{body.LookDownEnd:F0} neckCollapse={body.CollapseNeckLookingDown} lean={body.LookDownLean:F2}";
            });
            Command(console, "lean", "<perDegree> [maxDeg] [startDeg]", "look-down lean-back of the clone about its feet: degrees per degree of pitch beyond start, cap", a =>
            {
                FirstPersonBody body = LocalBody();
                if (body == null) { Refuse("lean", "no first-person body (fpbody.on)."); return null; }
                body.LeanPerDegree = a.Float(0, body.LeanPerDegree);
                body.LeanMax = a.Float(1, body.LeanMax);
                body.LeanStart = a.Float(2, body.LeanStart);
                return $"lean perDegree={body.LeanPerDegree:F2} max={body.LeanMax:F1} start={body.LeanStart:F0}";
            });
            Command(console, "eye", "<drop> [forward] [startDeg] [endDeg]", "look-down nod of the local camera: eye drop / forward move (m) at the end pitch, pitch range it grows over (the body stays put)", a =>
            {
                PlayerComponentsContainer player = LocalPlayer();
                PlayerCameraController cam = player != null ? player.CameraController : null;
                if (cam == null) { Refuse("eye", "no local player camera."); return null; }
                cam.LookDownEyeDrop = a.Float(0, cam.LookDownEyeDrop);
                cam.LookDownEyeForward = a.Float(1, cam.LookDownEyeForward);
                cam.LookDownEyeStart = a.Float(2, cam.LookDownEyeStart);
                cam.LookDownEyeEnd = a.Float(3, cam.LookDownEyeEnd);
                return $"eye drop={cam.LookDownEyeDrop:F3} forward={cam.LookDownEyeForward:F3} pitch={cam.LookDownEyeStart:F0}..{cam.LookDownEyeEnd:F0} now={cam.LookDownEyeOffset}";
            });
            Command(console, "swing", "<gain> [runLiftDeg] [walkLiftDeg] [handHold]", "walk/run swing of the clone's free upper arms: gain on the forward/back swing angle (1 = clip), forward lift while running / walking, hand hold 0..1 (hands/fingers keep the idle relation to the forearm while moving)", a =>
            {
                FirstPersonBody body = LocalBody();
                if (body == null || body.Swing == null) { Refuse("swing", "no first-person body (fpbody.on)."); return null; }
                FirstPersonArmSwing s = body.Swing;
                s.Gain = Mathf.Max(1f, a.Float(0, s.Gain));
                s.RunLiftDegrees = a.Float(1, s.RunLiftDegrees);
                s.WalkLiftDegrees = a.Float(2, s.WalkLiftDegrees);
                s.HandHold = Mathf.Clamp01(a.Float(3, s.HandHold));
                return $"swing gain={s.Gain:F2} runLift={s.RunLiftDegrees:F0} walkLift={s.WalkLiftDegrees:F0} handHold={s.HandHold:F2}";
            });
            Command(console, "air", "<jumpFwdDeg> [jumpOutDeg] [fallFwdDeg] [fallOutDeg]", "airborne pose of the clone's free upper arms: forward from hanging / out to the side while jumping (rising) and falling", a =>
            {
                FirstPersonBody body = LocalBody();
                if (body == null || body.Swing == null) { Refuse("air", "no first-person body (fpbody.on)."); return null; }
                FirstPersonArmSwing s = body.Swing;
                s.JumpForwardDegrees = a.Float(0, s.JumpForwardDegrees);
                s.JumpOutwardDegrees = a.Float(1, s.JumpOutwardDegrees);
                s.FallForwardDegrees = a.Float(2, s.FallForwardDegrees);
                s.FallOutwardDegrees = a.Float(3, s.FallOutwardDegrees);
                return $"air jump fwd={s.JumpForwardDegrees:F0} out={s.JumpOutwardDegrees:F0} fall fwd={s.FallForwardDegrees:F0} out={s.FallOutwardDegrees:F0}";
            });
            Command(console, "feet", "[on|off] [kneeForward]", "foot IK of the clone while it is lowered (crouch), knee hint distance in front of the animated knee (m)", a =>
            {
                FirstPersonBody body = LocalBody();
                if (body == null) { Refuse("feet", "no first-person body (fpbody.on)."); return null; }
                body.FootIk = a.Bool(0, body.FootIk);
                body.KneeForward = a.Float(1, body.KneeForward);
                return $"feet ik={body.FootIk} kneeForward={body.KneeForward:F2}";
            });
            Command(console, "shadow", "<pushFeet> <pushBody> [rampStart] [rampEnd]", "old-body shadow push away from the light (m) at the feet / on the body, ramp heights above the feet (0 0 = off)", a =>
            {
                FirstPersonBody body = LocalBody();
                if (body == null) { Refuse("shadow", "no first-person body (fpbody.on)."); return null; }
                body.ShadowPushFeet = a.Float(0, body.ShadowPushFeet);
                body.ShadowPushBody = a.Float(1, body.ShadowPushBody);
                body.ShadowRampStart = a.Float(2, body.ShadowRampStart);
                body.ShadowRampEnd = a.Float(3, body.ShadowRampEnd);
                return $"shadowPush feet={body.ShadowPushFeet:F3} body={body.ShadowPushBody:F3} ramp={body.ShadowRampStart:F2}..{body.ShadowRampEnd:F2}";
            });
            Command(console, "head", "[on|off]", "collapse the head bone (for a head that lives in the torso mesh)", a =>
            {
                FirstPersonBody body = LocalBody();
                if (body == null) { Refuse("head", "no first-person body (fpbody.on)."); return null; }
                return $"collapseHead={body.CollapseHead = a.Bool(0, body.CollapseHead)}";
            });
            Command(console, "third", "[off | yawDeg [pitchDeg] [distance] [targetHeight]]", "dev orbit camera around the own player that draws the networked body (the pose others see: device grips, items); yaw 0 = from behind, 180 = from the front; off = back to first person", a =>
            {
                PlayerComponentsContainer player = LocalPlayer();
                if (player == null || player.CameraController == null) { Refuse("third", "no local player camera."); return null; }
                var view = player.GetComponent<ThirdPersonDebugView>();
                if (a.Count > 0 && a.String(0) == "off")
                {
                    if (view != null) Object.Destroy(view);
                    return "third person off";
                }
                if (view == null)
                {
                    view = player.gameObject.AddComponent<ThirdPersonDebugView>();
                    view.Bind(player);
                }
                view.Yaw = a.Float(0, view.Yaw);
                view.Pitch = a.Float(1, view.Pitch);
                view.Distance = a.Float(2, view.Distance);
                view.TargetHeight = a.Float(3, view.TargetHeight);
                return $"third yaw={view.Yaw:F0} pitch={view.Pitch:F0} dist={view.Distance:F2} targetH={view.TargetHeight:F2}";
            });
        }

        public override string Status()
        {
            PlayerComponentsContainer player = LocalPlayer();
            if (player == null || player.BodyAnimator == null) return string.Empty;
            FirstPersonBody body = player.BodyAnimator.FirstPerson;
            if (body == null) return "exists=False";

            body.CountRenderers(out int rendererCount, out int vertexCount);
            Transform cam = body.CameraRoot;
            Vector3 toNeck = cam.InverseTransformPoint(body.Neck.position); // camera axes: x right, y up, z forward
            float feetY = body.PlayerRoot.position.y;
            return $"exists=True visible={body.IsVisible} cost={body.CostMs:F3}ms avg={body.AverageCostMs:F3}ms renderers={rendererCount} skinnedVerts={vertexCount} neck-in-camera=({toNeck.x:F3}, {toNeck.y:F3}, {toNeck.z:F3}) " +
                   $"neckH={body.Neck.position.y - feetY:F3} camH={cam.position.y - feetY:F3} rootShift={body.RootShift:F3} backShift={body.BackShift:F3} lookDown={body.LookDownDegrees:F1} neckCollapse={body.NeckCollapse:F2} " +
                   $"arm={body.ArmLength:F3} wristReach={body.ReachNeeded:F3} handW={body.HandWeight:F2} carryW={body.CarryWeight:F2} leftActionW={body.LeftActionWeight:F2} ikMissCm={body.HoldPinMissCm:F1} itemPullCm={body.HoldPullCm:F1} stationW={body.StationWeight:F2} digW={body.DigWeight:F2} suppressed={body.IsSuppressed}({body.SuppressReason}) eyeLocal={body.PlayerRoot.InverseTransformPoint(cam.position)} " +
                   $"back={body.NeckBehind:F3} down={body.NeckBelow:F3} maxShift={body.MaxVerticalShift:F3} crouchMaxShift={body.CrouchMaxVerticalShift:F3} lookDownCfg={body.LookDownBackShift:F2}@{body.LookDownStart:F0}..{body.LookDownEnd:F0} lean={body.LookDownLean:F2} collapseHead={body.CollapseHead} " +
                   $"lean={body.AppliedLean:F1}/{body.LeanMax:F0}deg k={body.LeanPerDegree:F2}@{body.LeanStart:F0} " +
                   (body.Swing != null ? $"swing move={body.Swing.Move:F2} run={body.Swing.Run:F2} gain={body.Swing.Gain:F2} handHold={body.Swing.HandHold:F2} rest={body.Swing.HasRest} air={body.Swing.Air:F2} fall={body.Swing.Fall:F2} " : "") +
                   $"handsInCam L={cam.InverseTransformPoint(body.LeftHand.position):F2} R={cam.InverseTransformPoint(body.RightHand.position):F2} " +
                   $"eyeDrop={(player.CameraController != null ? player.CameraController.LookDownEyeOffset.y : 0f):F3} " +
                   $"shadowPush feet={body.ShadowPushFeet:F3} body={body.ShadowPushBody:F3} ramp={body.ShadowRampStart:F2}..{body.ShadowRampEnd:F2}";
        }
    }
}
