using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Boot.Cheats
{
    /// <summary>
    /// In-place game restart (IGameRestartService): Game stays loaded, network and lobby persist,
    /// while world, train, players, items and monsters are recreated. Host only.
    /// </summary>
    [Serializable]
    public class RestartCheats : CheatModule
    {
        [Tooltip("Seed for Restart With Seed (hex, as in the log).")]
        [SerializeField] private string _seedInput = string.Empty;

        public override string Title => "Restart";

        public string SeedInput { get => _seedInput; set => _seedInput = value; }

        /// <summary>Same seed: the world is rebuilt identically.</summary>
        public void SameSeed() => RunAsync(false).Forget();

        /// <summary>Rebuilds the world with a new random seed.</summary>
        public void NewSeed() => RunAsync(true).Forget();

        /// <summary>Seed of the game before the current one (for when a restart happened before Same Seed was pressed).</summary>
        public void PreviousSeed() => PreviousSeedAsync().Forget();

        /// <summary>Explicit seed: 16 hex digits as in the log ("2E657C150BF785C9"); a "0x" prefix is allowed.</summary>
        public void WithSeed(string seedHex) => WithSeedAsync(seedHex).Forget();

        public UniTask<bool> SameSeedAsync() => RunAsync(newSeed: false);
        public UniTask<bool> NewSeedAsync() => RunAsync(newSeed: true);

        public async UniTask<bool> RunAsync(bool newSeed)
        {
            if (!TryGetService(nameof(RunAsync), out IGameRestartService restart)) return false;
            return await restart.RestartAsync(newSeed);
        }

        public async UniTask<bool> PreviousSeedAsync()
        {
            if (!TryGetService(nameof(PreviousSeed), out IGameRestartService restart)) return false;
            if (!restart.HasPreviousSeed)
            {
                Refuse(nameof(PreviousSeed), "no previous seed yet — nothing has been restarted in this session.");
                return false;
            }
            return await restart.RestartWithSeedAsync(restart.PreviousSeed);
        }

        public async UniTask<bool> WithSeedAsync(string seedHex)
        {
            if (!TryParseSeed(seedHex, out ulong seed))
            {
                Refuse(nameof(WithSeed), $"'{seedHex}' is not a valid hex seed.");
                return false;
            }
            return await WithSeedAsync(seed);
        }

        public async UniTask<bool> WithSeedAsync(ulong seed)
        {
            if (!TryGetService(nameof(WithSeed), out IGameRestartService restart)) return false;
            return await restart.RestartWithSeedAsync(seed);
        }

        /// <summary>
        /// Full reload: leave to MainMenu (network shut down, Game unloaded) and start a new game from there at once.
        /// Slower than in-place restart but resets every system. seedHex empty = random seed.
        /// </summary>
        public void ViaMenu(MenuRestartMode mode, string seedHex = null)
        {
            string command = $"{nameof(ViaMenu)}({mode})";
            ulong? seed = null;
            if (!string.IsNullOrWhiteSpace(seedHex))
            {
                if (!TryParseSeed(seedHex, out ulong parsed))
                {
                    Refuse(command, $"'{seedHex}' is not a valid hex seed.");
                    return;
                }
                seed = parsed;
            }
            if (mode == MenuRestartMode.Offline && !DevLaunchSettingsSO.OfflineHostSupported)
            {
                Refuse(command, "offline host is not supported in this build (WebGL?).");
                return;
            }
            if (mode == MenuRestartMode.EmptyLobby && DevLaunchSettingsSO.BootedOffline)
            {
                Refuse(command, "booted with Offline Netcode: no Unity Auth, so no lobbies. Turn the flag off and re-enter Play Mode.");
                return;
            }
            // In Game only the host may end the session for everyone; in MainMenu there is no network yet.
            bool inSession = NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;
            if (!TryGetService(command, out IGameRestartService restart) || inSession && !Gate(command)) return;

            restart.RequestMenuRestart(new MenuRestartRequest(mode, seed));
            Log($"Menu restart: {mode}, seed={(seed.HasValue ? SeedGenerator.Format(seed.Value) : "random")}");
        }

        private static bool TryParseSeed(string seedHex, out ulong seed)
        {
            string text = (seedHex ?? string.Empty).Trim();
            if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) text = text.Substring(2);
            return SeedGenerator.TryParse(text, out seed);
        }

        public bool IsRestarting => TryGetService(null, out IGameRestartService restart) && restart.IsRestarting;

        public int RestartCount => TryGetService(null, out IGameRestartService restart) ? restart.RestartCount : 0;

        public string PreviousSeedText =>
            TryGetService(null, out IGameRestartService restart) && restart.HasPreviousSeed
                ? SeedGenerator.Format(restart.PreviousSeed)
                : "none";

        public override void RegisterCommands(CheatConsole console)
        {
            Command(console, "same", "restart in place, same seed", SameSeed);
            Command(console, "new", "restart in place, new random seed", NewSeed);
            Command(console, "prev", "restart with the seed before the current one", PreviousSeed);
            Command(console, "seed", "<hex>", "restart with this seed", a => { WithSeed(a.String(0)); return null; });
            Command(console, "menu.offline", "[hex]", "full reload via MainMenu, offline host (random seed without arg)",
                a => { ViaMenu(MenuRestartMode.Offline, a.String(0, string.Empty)); return null; });
            Command(console, "menu.lobby", "[hex]", "full reload via MainMenu, empty public lobby (random seed without arg)",
                a => { ViaMenu(MenuRestartMode.EmptyLobby, a.String(0, string.Empty)); return null; });
            Command(console, "defeat", "[on|off]", "defeat system on/off (off = run never ends; no arg toggles)",
                a => { SetDefeat(a.String(0, string.Empty)); return null; });
        }

        /// <summary>Defeat on/off live (DevLaunchSettings Defeat Disabled). Server-side check, so it matters on the host.</summary>
        public void SetDefeat(string mode)
        {
            const string command = "defeat";
            if (!Gate(command, requireServer: false)) return;
            string m = (mode ?? string.Empty).Trim().ToLowerInvariant();
            if (m == "on") DevLaunchSettingsSO.DefeatDisabledActive = false;
            else if (m == "off") DevLaunchSettingsSO.DefeatDisabledActive = true;
            else if (m.Length == 0) DevLaunchSettingsSO.DefeatDisabledActive = !DevLaunchSettingsSO.DefeatDisabledActive;
            else
            {
                Refuse(command, $"'{mode}' is not on/off.");
                return;
            }
            Log($"Defeat system {(DevLaunchSettingsSO.DefeatDisabledActive ? "OFF: the run never ends" : "ON")}.");
        }

        public override string Status()
        {
            string seed = ServiceLocator.TryResolve(out IWorldSeedService worldSeed) && worldSeed.HasSeed
                ? SeedGenerator.Format(worldSeed.Seed)
                : "none";
            return $"restarting={IsRestarting} restarts={RestartCount} seed={seed} previous={PreviousSeedText} defeat={(DevLaunchSettingsSO.DefeatDisabledActive ? "off" : "on")}";
        }

        /// <summary>A null command is a silent diagnostic check with no logging.</summary>
        private bool TryGetService(string command, out IGameRestartService restart)
        {
            restart = null;
            if (command == null)
                return CheatManager.CheatsAllowed && ServiceLocator.TryResolve(out restart);

            // The service itself refuses clients with a clear log, so no server gate here.
            if (!Gate(command, requireServer: false)) return false;
            if (ServiceLocator.TryResolve(out restart)) return true;

            Refuse(command, "IGameRestartService is not available (not in Play Mode?).");
            return false;
        }
    }
}
