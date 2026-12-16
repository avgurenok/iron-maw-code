namespace Avgurenok.API
{
    public interface IPlayerLocalProfile : IService
    {
        string Nickname { get; }
        string PlayerId { get; }
        string SessionId { get; }

        // 🔄 Fires whenever Nickname changes after Awake — today that is the terminal's
        // SIGN command rewriting the register line.
        event System.Action<string> OnNicknameResolved;

        /// <summary>Hair color as an index of <see cref="HairPalette"/>. Random until the player picks one.</summary>
        byte HairColor { get; }

        /// <summary>Fires when the hair color changes (a pick, a cloud pull, a reroll after sign-out).</summary>
        event System.Action<byte> OnHairColorChanged;

        /// <summary>The outfit the contributor wears (catalog indices): the saved choice limited to owned pieces.</summary>
        PlayerOutfit Outfit { get; }

        /// <summary>Fires when the outfit changes. PlayerOutfitSync forwards it to the live player body.</summary>
        event System.Action<PlayerOutfit> OnOutfitChanged;

        /// <summary>
        /// The operator has written a name into the register through the SIGN command at
        /// least once. False on a cold install — Nickname still holds a placeholder then,
        /// and the terminal must ask for a signature before it prints an OPERATOR RECORD. ✍️
        /// </summary>
        bool HasSignature { get; }

        System.DateTime? ProfileCreationDate { get; }
        System.TimeSpan SystemUptime { get; }
        string TimeZoneName { get; }
        System.DateTime SystemLocalTime { get; }


        // ⏱️ Live values. SystemUptime/SystemLocalTime above are Awake-time snapshots —
        // by the time a session starts they can be an hour stale.
        System.DateTime CurrentLocalTime { get; }
        System.TimeSpan CurrentUptime { get; }
    }
}