namespace Avgurenok.API
{
    public record TypingConfig
    (
         float MinCharDelay,
         float MaxCharDelay,
         char EndTypedSymbol
    );
}