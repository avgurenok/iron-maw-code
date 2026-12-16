using Avgurenok.API;
using Avgurenok.GameFlow;

namespace Avgurenok.Boot
{
    internal class LobbyFlowFactory
    {
        internal bool TryCreate(DevLaunchSettingsSO devLaunchSettings, LobbySystemGlobalSettingsSO lobbySettings,
            out LobbyFlowCoordinator flowCoordinator)
        {
            if (!ServiceLocator.TryResolve(out ILobbyWriteService writeService))
            {
                flowCoordinator = null;
                return false;
            }
            if (!ServiceLocator.TryResolve(out ILobbyReadService readService))
            {
                flowCoordinator = null;
                return false;
            }
            if (!ServiceLocator.TryResolve(out ILobbyEventInterpreter eventInterpreter))
            {
                flowCoordinator = null;
                return false;
            }
            if (!ServiceLocator.TryResolve(out IPlayerLocalProfile localProfile))
            {
                flowCoordinator = null;
                return false;
            }
            if (!ServiceLocator.TryResolve(out IRuntimeRegistry runtimeRegistry))
            {
                flowCoordinator = null;
                return false;
            }
            if (!ServiceLocator.TryResolve(out IAuthenticator authenticator))
            {
                flowCoordinator = null;
                return false;
            }
            if (!ServiceLocator.TryResolve(out ILobbyListRefresher lobbyListRefresher))
            {
                flowCoordinator = null;
                return false;
            }
            if (!ServiceLocator.TryResolve(out IClientKickingService clientKickingService))
            {
                flowCoordinator = null;
                return false;
            }
            if (!ServiceLocator.TryResolve(out ILobbyStateService lobbyStateService))
            {
                flowCoordinator = null;
                return false;
            }
            if (!ServiceLocator.TryResolve(out INetworkSceneTransitioner sceneTransitioner))
            {
                flowCoordinator = null;
                return false;
            }
            if (!ServiceLocator.TryResolve(out IMenuSoundService menuSounds))
            {
                flowCoordinator = null;
                return false;
            }
            if (!ServiceLocator.TryResolve(out IConnectionWatchdogService connectionWatchdog))
            {
                flowCoordinator = null;
                return false;
            }

            if (!ServiceLocator.TryResolve(out IConnectionQualityService connectionQuality))
            {
                flowCoordinator = null;
                return false;
            }

            flowCoordinator = new LobbyFlowCoordinator(writeService, readService,
                eventInterpreter, localProfile,
                runtimeRegistry, authenticator,
                lobbyListRefresher, clientKickingService,
                lobbyStateService, sceneTransitioner, menuSounds, connectionWatchdog, connectionQuality,
                devLaunchSettings, lobbySettings);
            return true;
        }
    }
}
