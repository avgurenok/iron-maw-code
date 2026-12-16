using System;
using Unity.Netcode;

namespace Avgurenok.API
{
    /// <summary>A wearable slot of the player model. Serialized as a number: only append new values.</summary>
    public enum OutfitSlot : byte { Uniform, Boots, Face }

    /// <summary>
    /// What a contributor wears: one catalog index per slot (OutfitCatalogSO). Index 0 of every slot is the
    /// starting piece, so default(PlayerOutfit) is the starting outfit. Catalog lists are append-only, so an
    /// index means the same piece in every build that knows it; an unknown index falls back to 0.
    /// </summary>
    [Serializable]
    public struct PlayerOutfit : INetworkSerializeByMemcpy, IEquatable<PlayerOutfit>
    {
        public byte Uniform;
        public byte Boots;
        public byte Face;

        public PlayerOutfit(byte uniform, byte boots, byte face = 0)
        {
            Uniform = uniform;
            Boots = boots;
            Face = face;
        }

        public byte this[OutfitSlot slot] => slot switch
        {
            OutfitSlot.Uniform => Uniform,
            OutfitSlot.Boots => Boots,
            OutfitSlot.Face => Face,
            _ => 0,
        };

        /// <summary>A copy with one slot changed.</summary>
        public PlayerOutfit With(OutfitSlot slot, byte index)
        {
            PlayerOutfit copy = this;
            switch (slot)
            {
                case OutfitSlot.Uniform: copy.Uniform = index; break;
                case OutfitSlot.Boots: copy.Boots = index; break;
                case OutfitSlot.Face: copy.Face = index; break;
            }
            return copy;
        }

        /// <summary>One int for PlayerPrefs / lobby data: byte per slot, uniform lowest.</summary>
        public int Pack() => Uniform | Boots << 8 | Face << 16;

        public static PlayerOutfit Unpack(int packed) =>
            new((byte)(packed & 0xFF), (byte)((packed >> 8) & 0xFF), (byte)((packed >> 16) & 0xFF));

        public bool Equals(PlayerOutfit other) => Uniform == other.Uniform && Boots == other.Boots && Face == other.Face;
        public override bool Equals(object obj) => obj is PlayerOutfit other && Equals(other);
        public override int GetHashCode() => Pack();
        public static bool operator ==(PlayerOutfit a, PlayerOutfit b) => a.Equals(b);
        public static bool operator !=(PlayerOutfit a, PlayerOutfit b) => !a.Equals(b);
        public override string ToString() => $"uniform={Uniform} boots={Boots} face={Face}";
    }
}
