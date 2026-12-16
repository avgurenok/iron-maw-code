namespace Avgurenok.API
{
    public record CorruptionConfig
    (
        float CorruptChance,
        string CorruptedCharsWithoutSpaces,

        bool CorruptionFixingEnabled,
        float MinFixDelay,
        float MaxFixDelay
    );
}