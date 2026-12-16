namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Why a pickup request is (or would be) refused. None = the pickup is legal right now.
    /// Read by two consumers: the greyed-out outline BEFORE the E-press (prediction) and
    /// the nudge/audio reaction AFTER it (reaction). Same function, so they can't disagree. 🚫
    /// </summary>
    public enum PickupRefusal
    {
        None = 0,

        /// <summary>Target itself isn't takeable — already held, frozen, not spawned yet.</summary>
        ItemUnavailable = 1,

        /// <summary>A Big item fills both hands. Nothing at all can be lifted until it's dropped.</summary>
        BothHandsOccupied = 2,

        /// <summary>Big pickup, but the Small item in hand has no free pocket to be stowed into.</summary>
        NoRoomToStow = 3,

        /// <summary>Small pickup, but hand and both pockets are all occupied.</summary>
        AllSlotsFull = 4,

        /// <summary>A ghost whose carry grip is too spent to lift anything yet.</summary>
        GhostGripSpent = 5
    }

    public static class PickupRefusalExtensions
    {
        /// <summary>
        /// True when the blocker is what the player is CARRYING, not the target item — those are
        /// the only cases where nudging the hand item makes sense ("this is what's in your way").
        /// </summary>
        public static bool IsCarryingProblem(this PickupRefusal refusal) =>
            refusal is PickupRefusal.BothHandsOccupied
                    or PickupRefusal.NoRoomToStow
                    or PickupRefusal.AllSlotsFull;
    }
}