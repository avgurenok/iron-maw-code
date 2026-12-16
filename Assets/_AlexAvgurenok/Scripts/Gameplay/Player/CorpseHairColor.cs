namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The corpse keeps the hair color of the player who died. DeadClientId is a NetworkVariable on the corpse, so every
    /// machine resolves the same registry entry and paints the same color; nothing extra is sent.
    /// </summary>
    public class CorpseHairColor : PlayerHairColor
    {
        private PlayerCorpse _corpse;

        protected override ulong HairOwnerClientId
        {
            get
            {
                if (_corpse == null) _corpse = GetComponent<PlayerCorpse>();
                return _corpse != null ? _corpse.DeadClientId : ulong.MaxValue;
            }
        }
    }
}
