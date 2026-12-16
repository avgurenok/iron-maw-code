namespace Avgurenok.API
{
    public interface IPlayerInfoWriteService : IService
    {
        /// <summary>
        /// Writes the operator's name to the register. Always stored upper-invariant
        /// regardless of the case it arrives in — enforced here, once, so nothing that later
        /// reads Nickname (terminal, crew manifest, lobby, voice roster) has to re-normalize it.
        /// </summary>
        void SetNickname(string newName);

        /// <summary>Stores the hair color (a <see cref="HairPalette"/> index). Raises OnHairColorChanged when it differs.</summary>
        void SetHairColor(byte index);

        /// <summary>
        /// Stores the outfit choice (PlayerPrefs). Refused with a LogWarning when a piece is not owned
        /// (ISovereignWallet.OwnsOutfit). Raises OnOutfitChanged when the worn outfit changes; a spawned local player
        /// re-dresses at once and every client sees it.
        /// </summary>
        void SetOutfit(PlayerOutfit outfit);

        /// <summary>
        /// Clears the current operator's signature (nickname + signed flag) and drops back to
        /// an anonymous placeholder name. Deliberately leaves PlayerId
        /// untouched. Used by the terminal's RELIEVE command. ✍️
        /// </summary>
        void RelieveOperator();

        /// <summary>
        /// The local store was wiped (IUserDataResetService): forget everything and start over as on a first
        /// launch — new PlayerId and register entry, placeholder name, no signature. Raises OnNicknameResolved.
        /// </summary>
        void ForgetUser();
    }
}
