using System;
using System.Linq;
using System.Threading;
using System.Collections.Generic;
using Unity.Services.Lobbies;
using Unity.Services.Lobbies.Models;
using UnityEngine;
using Avgurenok.API;
using Cysharp.Threading.Tasks;

namespace Avgurenok.Core
{
    public class LobbyQueryService : ILobbyQueryService
    {
        public async UniTask<QueryResultPage> QueryLobbiesAsync(QueryLobbiesOptions options = null, CancellationToken cancellationToken = default)
        {
            try
            {
                options ??= new QueryLobbiesOptions { Count = 20 };

                var response = await LobbyService.Instance
                    .QueryLobbiesAsync(options)
                    .AsUniTask()
                    .AttachExternalCancellation(cancellationToken);

                var results = response.Results ?? new List<Lobby>();
                return new QueryResultPage(results.ToList(), response.ContinuationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"LobbyQueryService.QueryLobbiesAsync failed: {ex}");
                throw;
            }
        }
    }
}