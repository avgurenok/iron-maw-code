using Unity.Netcode;
using System;
using Unity.Collections;

public struct ChatMessage : INetworkSerializable
{
    public ulong SenderId;
    public FixedString128Bytes SenderName;
    public FixedString512Bytes Text;
    public long Timestamp; // Unix time

    public bool IsSystem => SenderId == ulong.MaxValue;
    public bool IsHost => !IsSystem && SenderId == NetworkManager.ServerClientId;

    public void NetworkSerialize<T>(BufferSerializer<T> serializer)
        where T : IReaderWriter
    {
        serializer.SerializeValue(ref SenderId);
        serializer.SerializeValue(ref SenderName);
        serializer.SerializeValue(ref Text);
        serializer.SerializeValue(ref Timestamp);
    }
}