public static class Keys
{
    public const string IsReady = "IsReady";
    public const string True = "True";
    public const string False = "False";
    public const string Nickname = "Nickname";

    /// <summary>PlayerPrefs flag: the operator has signed the register at least once (SIGN command).</summary>
    public const string OperatorSigned = "OperatorSigned";
    public const string RelayJoinCode = "RelayJoinCode";

    /// <summary>
    /// Lobby data (public): Relay region of the host allocation. Voice maps it to a Photon region so every
    /// member lands in the same one; the crew list rates the link to the host by it.
    /// </summary>
    public const string RelayRegion = "RelayRegion";

    /// <summary>Lobby data (public): host round trip to its Relay region in ms, empty if not measured.</summary>
    public const string HostRelayRttMs = "HostRelayRtt";
    public const string Password = "Password";
    public const string ColorIndex = "ColorIndex";

    /// <summary>Lobby player data (member-visible): the contributor's longest distance of one run, whole meters as text.</summary>
    public const string BestMeters = "BestMeters";

    /// <summary>PlayerPrefs key and lobby player data (member-visible): the hair color, a palette index 0-255 as text.</summary>
    public const string HairColor = "HairColor";

    /// <summary>PlayerPrefs key: the outfit, PlayerOutfit.Pack() as an int.</summary>
    public const string Outfit = "Outfit";

    /// <summary>Lobby data: hex seed of the procedural world (SeedGenerator.Format). Written by the host on create.</summary>
    public const string WorldSeed = "WorldSeed";

    /// <summary>Lobby data (public): why the host is about to delete the lobby, read by members on LobbyDeleted.</summary>
    public const string CloseReason = "CloseReason";
    public const string CloseReasonIdle = "Idle";

    /// <summary>Lobby data (public): UTC ticks when a lost run reopened the crew; its age counts from here, not from creation.</summary>
    public const string ReopenedAt = "ReopenedAt";
}
