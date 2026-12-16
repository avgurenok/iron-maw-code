using System;
using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// A fixed device a player takes over with both hands (harpoon launcher, future mounted devices). While operating,
    /// StationOperatorController hands the device the steering input and copies back the body and view poses it asks
    /// for. The server decides who operates (IsOperatedBy); the device syncs its own aim.
    /// </summary>
    public interface IOperableStation
    {
        /// <summary>Bottom-of-screen controls line while operating (ControlPromptCaption).</summary>
        string ControlsPrompt { get; }

        /// <summary>False once the device is despawned or dismantled; the operator lets go.</summary>
        bool IsAvailable { get; }

        /// <summary>Root of the device's own colliders: ignored by the operator's standing checks.</summary>
        Transform StationRoot { get; }

        bool IsOperatedBy(ulong clientId);

        /// <summary>
        /// Owner of the operator only. turnAxis is -1..1 (A/D), pitchDeltaDegrees is this frame's look delta (positive is
        /// up). canStandAt tests a candidate operator root position; the device must not turn the body into a blocked spot.
        /// </summary>
        void Owner_Steer(float turnAxis, float pitchDeltaDegrees, float deltaTime, Func<Vector3, bool> canStandAt);

        /// <summary>Owner of the operator only: the operator let go. Tells the server; never throws if already released.</summary>
        void Owner_Release();

        /// <summary>Owner of the operator only: LMB pressed (harpoon: fire).</summary>
        void Owner_PrimaryAction();

        /// <summary>Owner of the operator only: RMB pressed (harpoon: reel in).</summary>
        void Owner_SecondaryAction();

        /// <summary>World pose of the operator's feet (player root): position and facing.</summary>
        Pose OperatorPose { get; }

        /// <summary>World pose of the operator's view.</summary>
        Pose ViewPose { get; }

        /// <summary>View pitch in degrees, positive is down (PlayerCameraController convention).</summary>
        float ViewPitchDegrees { get; }

        float ViewFovDeltaDegrees { get; }

        /// <summary>World velocity of the operator's own motion around the device (leg animation), without the train.</summary>
        Vector3 OperatorVelocity { get; }

        /// <summary>
        /// Hand IK targets (wrist poses). False if the device has none. A null left hand = one-handed device: the left arm
        /// keeps its clip (the right hand is required).
        /// </summary>
        bool TryGetGrips(out Transform leftHand, out Transform rightHand);

        /// <summary>
        /// Elbow IK hints for the grips (where the elbows point). False = the body's generic hints (elbows out to the sides,
        /// fine for handles at chest height, chicken wings for hands up near the face).
        /// </summary>
        bool TryGetElbowHints(out Transform leftElbow, out Transform rightElbow);
    }

    /// <summary>Every spawned IOperableStation on this machine, so bodies can find the device their player operates.</summary>
    public static partial class OperableStations
    {
        [AutoStaticsCleanup]
        private static readonly List<IOperableStation> Active = new();

        public static void Add(IOperableStation station)
        {
            if (station != null && !Active.Contains(station)) Active.Add(station);
        }

        public static void Remove(IOperableStation station) => Active.Remove(station);

        /// <summary>The device <paramref name="clientId"/> operates right now, or null.</summary>
        public static IOperableStation FindOperatedBy(ulong clientId)
        {
            for (int i = 0; i < Active.Count; i++)
                if (Active[i].IsAvailable && Active[i].IsOperatedBy(clientId)) return Active[i];
            return null;
        }
    }
}
