using System;

namespace Avgurenok.API
{
    public static class SeedGenerator
    {
        /// <summary>
        /// Uses Guid instead of RandomNumberGenerator: the crypto provider is not guaranteed in WebGL,
        /// while Guid.NewGuid always works. A world seed does not need cryptographic strength.
        /// </summary>
        public static ulong GenerateRandomSeed()
        {
            byte[] bytes = Guid.NewGuid().ToByteArray();
            return BitConverter.ToUInt64(bytes, 0) ^ BitConverter.ToUInt64(bytes, 8);
        }

        /// <summary>Short seed form for logs and lobbies: 16 hex characters.</summary>
        public static string Format(ulong seed) => seed.ToString("X16");

        public static bool TryParse(string text, out ulong seed)
            => ulong.TryParse(text, System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out seed);
    }
}
