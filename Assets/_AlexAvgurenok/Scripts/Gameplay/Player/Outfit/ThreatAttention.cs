using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The one hook monsters read to treat a player as a louder target (outfit perk MonsterAttention, Executive boots
    /// x1.3). Server-side, from the synced outfit. 1 = no effect. The Persecutor never reads it (design: excluded).
    /// Balance rule (user 2026-12-08: a crew all in boots must not flood the map): the debuff is mostly PERSONAL.
    /// - Full A, only against the wearer: notice ranges (Range), target-pick weight (Weight), owl lock-on and dog bite
    ///   cadence, hunter ramp (Delay / x A).
    /// - Soft (half the bonus, Soft*): things that also pace monsters for the crew: owl pause after attacking the wearer,
    ///   hunter trigger time and trail per wearer.
    /// - Team (Team): crew-wide spawn pressure (owl exposure) from the loudest exposed player, never stacking per wearer.
    /// </summary>
    public static class ThreatAttention
    {
        /// <summary>Share of the attention bonus used by Soft* and Team (0.5: A 1.3 -> 1.15).</summary>
        public const float SoftShare = 0.5f;

        /// <summary>Soft attention: 1 + (A - 1) x SoftShare.</summary>
        public static float Soft(PlayerComponentsContainer player) => 1f + (Of(player) - 1f) * SoftShare;

        /// <summary>A delay that also paces monsters for the crew: seconds / Soft.</summary>
        public static float SoftDelay(PlayerComponentsContainer player, float seconds) => seconds / Soft(player);

        /// <summary>Crew-wide factor from the loudest relevant player's attention: the same for 1 or 4 wearers.</summary>
        public static float Team(float loudestAttention) => 1f + (Mathf.Max(1f, loudestAttention) - 1f) * SoftShare;

        /// <summary>Attention factor of <paramref name="player"/> (>= 1; 1 for null / no outfit).</summary>
        public static float Of(PlayerComponentsContainer player)
        {
            PlayerOutfitSync outfit = player != null ? player.Outfit : null;
            return outfit != null ? Mathf.Max(1f, outfit.Perks.MonsterAttention) : 1f;
        }

        /// <summary>A notice / aggro distance for this player: range x A.</summary>
        public static float Range(PlayerComponentsContainer player, float range) => range * Of(player);

        /// <summary>A notice / spawn delay or attack pause against this player: seconds / A.</summary>
        public static float Delay(PlayerComponentsContainer player, float seconds) => seconds / Of(player);

        /// <summary>A target-pick weight or exposure rate of this player: weight x A.</summary>
        public static float Weight(PlayerComponentsContainer player, float weight) => weight * Of(player);
    }
}
