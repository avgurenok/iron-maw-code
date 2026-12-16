using Cysharp.Threading.Tasks;
using System.Threading;
using System.Threading.Tasks;
using Unity.Services.Lobbies;

namespace Avgurenok.API
{
    public interface ILobbyQueryService : IService
    {
        /// <summary>
        /// Queries lobbies with options (filters, paging, etc.). Returns a result page and a continuation token (may be null).
        /// </summary>
        UniTask<QueryResultPage> QueryLobbiesAsync(QueryLobbiesOptions options = null, CancellationToken cancellationToken = default);
    }
}