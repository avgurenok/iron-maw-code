using Unity.Netcode;

namespace Avgurenok.Gameplay
{
    /// <summary>How a target reacts to the knife; drives the hit effect and sound. Sent over RPC as a number, so only append values.</summary>
    public enum KnifeHitKind : byte
    {
        None,
        Flesh,   // living body: damage, blood, a meat piece
        Butcher, // corpse/carcass: cut into pieces, body disappears
    }

    /// <summary>Server-side description of one knife strike. The knife decides nothing; it only informs the target.</summary>
    public readonly struct KnifeStrike
    {
        /// <summary>Who strikes (on the server). Equals the target for a self-cut.</summary>
        public readonly PlayerComponentsContainer Attacker;
        public readonly int Damage;

        /// <summary>Meat piece prefab; the target spawns it itself if the strike yields one.</summary>
        public readonly NetworkObject MeatPrefab;

        public KnifeStrike(PlayerComponentsContainer attacker, int damage, NetworkObject meatPrefab)
        {
            Attacker = attacker;
            Damage = damage;
            MeatPrefab = meatPrefab;
        }
    }

    /// <summary>
    /// Something the knife can cut: a living player (PlayerHealth), a corpse (PlayerCorpse), a MeatDog.
    /// The knife OWNER detects the hit (real camera and aim) and plays the effect/sound immediately by
    /// <see cref="KnifeHitKind"/>. Damage, meat, blood and body removal are server-only, via
    /// <see cref="Server_TakeKnifeHit"/>, after a distance check against the server's world state.
    /// Targets resolve through PlayerComponentsContainer because the player's collider is on the root
    /// while PlayerHealth lives on [Status] (see Knife.ResolveTarget).
    /// </summary>
    public interface IKnifeTarget
    {
        /// <summary>What a hit would do right now (None: nothing to cut, e.g. body already dead or held).</summary>
        KnifeHitKind KnifeHitKind { get; }

        /// <summary>Server-only.</summary>
        void Server_TakeKnifeHit(in KnifeStrike strike);
    }
}
