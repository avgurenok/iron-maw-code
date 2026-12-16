using Unity.Scripting.LifecycleManagement;

namespace Avgurenok.Gameplay
{
    /// <summary>Machine voice of the loading screen: clerical, cosmopolitan, unbothered (see the Stratum lore).</summary>
    public static class LoadingScreenCopy
    {
        public const string DispatchStatus = "DISPATCH IN PROGRESS";
        public const string ReturnStatus = "RETURNING";
        public const string ShaderWarmupNote = "Compiling shaders: {0}%";

        public const string RosterTitle = "CONTRIBUTORS ASSIGNED";
        public const string RosterRecordTitle = "LONGEST DISTANCE";
        public const string RosterContactLost = "CONTACT LOST";

        // Gameplay tips on the return screen; never name monsters.
        [NoAutoStaticsCleanup]
        public static readonly string[] ReturnNotices =
        {
            "Advice: only the Carrier is safe ground. Board it first, look back later.",
            "Advice: those who wander off alone are followed. Leave the Carrier together.",
            "Advice: the herd ignores a Contributor who walks. It flees from one who runs.",
            "Advice: what circles above grows calmer while nobody stays in the open.",
            "Advice: each Repository hides a few items on its platform, out of sight of the Carrier.",
            "Advice: a pouch holds five small items. The furnace burns them all at once.",
            "Advice: heavy cargo slows you down and costs more breath at a run.",
            "Advice: a hook in an item or a crewmate holds at any range. Reel them in from anywhere.",
            "Advice: a fallen Contributor can still carry coal and print notes. Read the paper.",
            "Advice: ice fields keep valuables at the center. Warmth leaves faster there.",
            "Advice: every leg without a loss raises the payout for good.",
            "Advice: a body that was burned or butchered can no longer save the streak.",
            "Advice: the well pays only for Remnants. Anything else is lost.",
        };
    }
}
