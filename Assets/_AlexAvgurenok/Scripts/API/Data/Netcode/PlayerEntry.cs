namespace Avgurenok.API
{
    public record PlayerEntry
    (
        string PlayerId,
        string Nickname,
        bool IsHost,
        bool IsLocal,
        bool IsReady,
        /// <summary>Longest distance of one run, whole meters; -1 when the player did not publish one.</summary>
        int BestMeters = -1,
        /// <summary>Hair color palette index; -1 when the player did not publish one.</summary>
        int HairColor = -1
    );
}
