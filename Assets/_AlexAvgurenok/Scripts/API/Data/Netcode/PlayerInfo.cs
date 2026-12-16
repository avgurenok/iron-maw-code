using System;
using System.Text;
using Unity.Collections;
using Unity.Netcode;

/// <summary>
/// Serializable player data. LobbyPlayerId is the stable primary key;
/// ClientId is a secondary key that can change on reconnect.
/// </summary>
[Serializable]
public struct PlayerInfo : INetworkSerializable, IEquatable<PlayerInfo>
{
    /// <summary>UTF-8 payload of FixedString64Bytes — 64 total minus the length header and terminator.</summary>
    public const int NicknameMaxBytes = 61;

    /// <summary>Unity Lobby Player ID: a string GUID, stable for the whole session.</summary>
    public FixedString64Bytes LobbyPlayerId;

    /// <summary>NGO ClientId; may change on reconnect.</summary>
    public ulong ClientId;

    /// <summary>Player nickname. Assign ONLY via SetNickname (see the note there).</summary>
    public FixedString64Bytes Nickname;

    /// <summary>Color index into the shared palette (0-7); cheaper to send than Color32.</summary>
    public byte ColorIndex;

    /// <summary>Longest distance of one run (whole meters) the player published in the lobby. Meaningful only with HasBestMeters.</summary>
    public int BestMeters;

    /// <summary>False until the lobby data carried a longest distance (old client, offline stub): the UI shows dashes.</summary>
    public bool HasBestMeters;

    /// <summary>Hair color: an index of HairPalette. Meaningful only with HasHairColor.</summary>
    public byte HairColor;

    /// <summary>False until the lobby data carried a hair color (old client): nothing is tinted then.</summary>
    public bool HasHairColor;

    /// <summary>Player pressed Ready; stored here to sync to all clients.</summary>
    public bool IsReady;

    /// <summary>Connection is active. Set by the host on disconnect/reconnect.</summary>
    public bool IsConnected;

    /// <summary>
    /// FixedString's implicit conversion from string THROWS on overflow instead of truncating.
    /// Cyrillic costs 2 bytes per char and emoji up to 4, so a short-looking name may not fit.
    /// All nickname assignments must go through here.
    /// </summary>
    public void SetNickname(string source) => Nickname = ToFixedNickname(source);

    public static FixedString64Bytes ToFixedNickname(string source) =>
        string.IsNullOrEmpty(source) ? default : new FixedString64Bytes(TruncateToUtf8Bytes(source, NicknameMaxBytes));

    private static string TruncateToUtf8Bytes(string source, int maxBytes)
    {
        if (Encoding.UTF8.GetByteCount(source) <= maxBytes)
        {
            return source;
        }

        int usedBytes = 0;
        for (int i = 0; i < source.Length; i++)
        {
            // Never split a surrogate pair: half a pair is not valid UTF-8.
            int charCount = char.IsHighSurrogate(source[i]) && i + 1 < source.Length ? 2 : 1;
            int cost = Encoding.UTF8.GetByteCount(source.ToCharArray(i, charCount));

            if (usedBytes + cost > maxBytes)
            {
                return source[..i];
            }

            usedBytes += cost;
            i += charCount - 1;
        }
        return source;
    }

    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
        serializer.SerializeValue(ref LobbyPlayerId);
        serializer.SerializeValue(ref ClientId);

        if (serializer.IsWriter)
        {
            var writer = serializer.GetFastBufferWriter();
            writer.WriteValueSafe(Nickname);
        }
        else
        {
            var reader = serializer.GetFastBufferReader();
            reader.ReadValueSafe(out Nickname);
        }

        serializer.SerializeValue(ref ColorIndex);
        serializer.SerializeValue(ref BestMeters);
        serializer.SerializeValue(ref HasBestMeters);
        serializer.SerializeValue(ref HairColor);
        serializer.SerializeValue(ref HasHairColor);
        serializer.SerializeValue(ref IsReady);
        serializer.SerializeValue(ref IsConnected);
    }

    // NetworkList needs Equals to compare every field so any player change is propagated.
    public bool Equals(PlayerInfo other) =>
        LobbyPlayerId.Equals(other.LobbyPlayerId) &&
        ClientId == other.ClientId &&
        Nickname.Equals(other.Nickname) &&
        ColorIndex == other.ColorIndex &&
        BestMeters == other.BestMeters &&
        HasBestMeters == other.HasBestMeters &&
        HairColor == other.HairColor &&
        HasHairColor == other.HasHairColor &&
        IsReady == other.IsReady &&
        IsConnected == other.IsConnected;

    public override int GetHashCode() =>
        HashCode.Combine(HashCode.Combine(LobbyPlayerId, ClientId, Nickname, ColorIndex, IsReady, IsConnected), BestMeters, HasBestMeters, HairColor, HasHairColor);

    public override string ToString() =>
        $"[{Nickname}] lobby={LobbyPlayerId} client={ClientId} ready={IsReady} connected={IsConnected}";
}