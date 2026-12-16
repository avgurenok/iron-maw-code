using Cysharp.Threading.Tasks;

namespace Avgurenok.API
{
    internal interface ILobbyListRefresher : IService
    {
        void StartSafeRefreshing();
        void RefreshOnceSafe();
        UniTask<bool> TryRefreshOnceSafeAsync();
        void StopRefreshing();
    }
}
