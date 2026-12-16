using System.Collections.Generic;
using Unity.Services.Lobbies.Models;

public record QueryResultPage(List<Lobby> Lobbies, string ContinuationToken);