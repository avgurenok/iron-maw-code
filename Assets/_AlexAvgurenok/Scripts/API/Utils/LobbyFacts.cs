using System;
using Unity.Services.Lobbies.Models;

namespace Avgurenok.API
{
    /// <summary>Read-only questions about a queried or cached lobby, shared by the crew list and matchmaking.</summary>
    public static class LobbyFacts
    {
        public static string GetData(Lobby lobby, string key) =>
            lobby?.Data != null && lobby.Data.TryGetValue(key, out DataObject value) ? value?.Value : null;

        public static bool HasPassword(Lobby lobby) => !string.IsNullOrWhiteSpace(GetData(lobby, Keys.Password));

        public static int PlayerCount(Lobby lobby) => lobby?.Players?.Count ?? 0;

        public static bool HasFreeSeat(Lobby lobby) => lobby != null && PlayerCount(lobby) < lobby.MaxPlayers;

        /// <summary>Time since the crew was opened: creation, or the last reopen after a lost run (Keys.ReopenedAt).</summary>
        public static TimeSpan Age(Lobby lobby)
        {
            if (lobby == null || lobby.Created == default) return TimeSpan.Zero;
            DateTime openedAt = lobby.Created.ToUniversalTime();
            if (long.TryParse(GetData(lobby, Keys.ReopenedAt), out long ticks) && ticks > openedAt.Ticks && ticks <= DateTime.UtcNow.Ticks)
                openedAt = new DateTime(ticks, DateTimeKind.Utc);
            return DateTime.UtcNow - openedAt;
        }

        /// <summary>The host announced an idle close, or the lobby is old enough that it must have been one.</summary>
        public static bool WasClosedForIdle(Lobby lobby, TimeSpan idleLimit) =>
            GetData(lobby, Keys.CloseReason) == Keys.CloseReasonIdle
            || Age(lobby) >= idleLimit - TimeSpan.FromMinutes(1);
    }
}
