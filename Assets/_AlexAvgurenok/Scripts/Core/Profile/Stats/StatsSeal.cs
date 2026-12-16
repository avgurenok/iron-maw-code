using System;
using System.Security.Cryptography;
using System.Text;

namespace Avgurenok.Core
{
    internal enum SealOpenResult
    {
        Ok,
        /// <summary>Nothing stored.</summary>
        Missing,
        /// <summary>Stored but unreadable: edited, truncated, or sealed for another record.</summary>
        Tampered,
    }

    /// <summary>
    /// Seals the statistics so only this game can read them back. Encrypt-then-MAC, both from HMAC-SHA256:
    /// the keystream is HMAC(encKey, iv || counter) and the tag covers header, iv and ciphertext. The keys are derived
    /// from a master built at runtime (no key literal sits in the assembly) and the record's binding string, so a blob
    /// copied from another record or another account fails its tag. HMAC instead of AES on purpose: it works on every
    /// player platform, WebGL included, with no provider lookup.
    /// A client-side secret is obfuscation, not security; the point is that an edit never reads as valid.
    /// </summary>
    internal static class StatsSeal
    {
        private const byte Magic = 0xB7;
        private const byte Version = 1;
        private const int IvLength = 16;
        private const int TagLength = 32;
        private const int BlockLength = 32;

        public static string Seal(byte[] plain, string binding)
        {
            DeriveKeys(binding, out byte[] encKey, out byte[] macKey);
            byte[] iv = Guid.NewGuid().ToByteArray();

            byte[] packet = new byte[2 + IvLength + plain.Length + TagLength];
            packet[0] = Magic;
            packet[1] = Version;
            Buffer.BlockCopy(iv, 0, packet, 2, IvLength);
            ApplyKeystream(encKey, iv, plain, packet, 2 + IvLength);

            using var mac = new HMACSHA256(macKey);
            byte[] tag = mac.ComputeHash(packet, 0, packet.Length - TagLength);
            Buffer.BlockCopy(tag, 0, packet, packet.Length - TagLength, TagLength);
            return Convert.ToBase64String(packet);
        }

        public static SealOpenResult Open(string sealedText, string binding, out byte[] plain)
        {
            plain = null;
            if (string.IsNullOrEmpty(sealedText)) return SealOpenResult.Missing;

            byte[] packet;
            try { packet = Convert.FromBase64String(sealedText); }
            catch (FormatException) { return SealOpenResult.Tampered; }

            if (packet.Length < 2 + IvLength + TagLength || packet[0] != Magic || packet[1] != Version)
                return SealOpenResult.Tampered;

            DeriveKeys(binding, out byte[] encKey, out byte[] macKey);
            using var mac = new HMACSHA256(macKey);
            byte[] expected = mac.ComputeHash(packet, 0, packet.Length - TagLength);
            if (!ConstantTimeEquals(expected, packet, packet.Length - TagLength)) return SealOpenResult.Tampered;

            byte[] iv = new byte[IvLength];
            Buffer.BlockCopy(packet, 2, iv, 0, IvLength);
            int length = packet.Length - 2 - IvLength - TagLength;
            byte[] cipher = new byte[length];
            Buffer.BlockCopy(packet, 2 + IvLength, cipher, 0, length);

            plain = new byte[length];
            ApplyKeystream(encKey, iv, cipher, plain, 0);
            return SealOpenResult.Ok;
        }

        private static void ApplyKeystream(byte[] encKey, byte[] iv, byte[] input, byte[] output, int outputOffset)
        {
            using var prf = new HMACSHA256(encKey);
            byte[] counterBlock = new byte[IvLength + 4];
            Buffer.BlockCopy(iv, 0, counterBlock, 0, IvLength);
            for (int offset = 0, counter = 0; offset < input.Length; offset += BlockLength, counter++)
            {
                counterBlock[IvLength] = (byte)counter;
                counterBlock[IvLength + 1] = (byte)(counter >> 8);
                counterBlock[IvLength + 2] = (byte)(counter >> 16);
                counterBlock[IvLength + 3] = (byte)(counter >> 24);
                byte[] block = prf.ComputeHash(counterBlock);
                int n = Math.Min(BlockLength, input.Length - offset);
                for (int i = 0; i < n; i++) output[outputOffset + offset + i] = (byte)(input[offset + i] ^ block[i]);
            }
        }

        private static bool ConstantTimeEquals(byte[] expected, byte[] packet, int tagOffset)
        {
            int diff = 0;
            for (int i = 0; i < TagLength; i++) diff |= expected[i] ^ packet[tagOffset + i];
            return diff == 0;
        }

        private static void DeriveKeys(string binding, out byte[] encKey, out byte[] macKey)
        {
            byte[] master = BuildMaster();
            byte[] bound = Encoding.UTF8.GetBytes(binding ?? string.Empty);
            using var kdf = new HMACSHA256(master);
            encKey = kdf.ComputeHash(Concat(new byte[] { 0x65 }, bound));
            macKey = kdf.ComputeHash(Concat(new byte[] { 0x6D }, bound));
        }

        // The master is computed, never stored: an xorshift stream folded through SHA-256. Changing any constant
        // here makes every sealed record in the field unreadable (it reads as tampered and falls to zero), so don't.
        private static byte[] BuildMaster()
        {
            ulong state = 0x9E3779B97F4A7C15UL ^ 0x1D872B41A5C3F0E7UL;
            byte[] raw = new byte[64];
            for (int i = 0; i < raw.Length; i++)
            {
                state ^= state << 13;
                state ^= state >> 7;
                state ^= state << 17;
                raw[i] = (byte)((state >> ((i % 8) * 8)) ^ (ulong)(0xA5 + i * 31));
            }
            using var sha = SHA256.Create();
            return sha.ComputeHash(raw);
        }

        private static byte[] Concat(byte[] a, byte[] b)
        {
            byte[] result = new byte[a.Length + b.Length];
            Buffer.BlockCopy(a, 0, result, 0, a.Length);
            Buffer.BlockCopy(b, 0, result, a.Length, b.Length);
            return result;
        }
    }
}
