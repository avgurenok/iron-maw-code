using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Boot.Cheats
{
    /// <summary>
    /// Quick crew setup for multi-instance tests (MPPM clones, two machines), through the same menu flow as the buttons:
    /// net.host on one instance, net.join on the others, then net.start on the host (everyone is marked ready).
    /// Main menu only, online boot (Offline Netcode has no lobby).
    /// </summary>
    public class NetCheats : CheatModule
    {
        public override string Title => "Net";

        public override string Status()
        {
            var nm = NetworkManager.Singleton;
            Bootstrapper boot = UnityEngine.Object.FindAnyObjectByType<Bootstrapper>();
            string lobby = boot != null && boot.LobbyFlow != null ? boot.LobbyFlow.DevLobbySummary() : "no flow";
            return $"lobby={lobby} ngo={(nm == null ? "off" : nm.IsServer ? "host" : nm.IsClient ? "client" : "off")} " +
                   $"clients={(nm != null && nm.IsServer ? nm.ConnectedClientsIds.Count : 0)} offlineBoot={DevLaunchSettingsSO.BootedOffline}";
        }

        public override void RegisterCommands(CheatConsole console)
        {
            Command(console, "host", "", "open a crew from the main menu (then net.join on the other instances)", _ =>
            {
                if (!TryFlow("host", out var flow)) return null;
                Run("host", async () =>
                {
                    await flow.DevHostOpenCrewAsync();
                    flow.DevSetReady(true);
                    return "crew open: " + Status();
                });
                return "opening a crew...";
            });
            Command(console, "join", "[code]", "join the first open crew (or the one with this code), ready at once", a =>
            {
                if (!TryFlow("join", out var flow)) return null;
                string code = a.String(0);
                Run("join", async () =>
                {
                    string result = await flow.DevJoinCrewAsync(code);
                    flow.DevSetReady(true);
                    return result;
                });
                return "looking for a crew...";
            });
            Command(console, "ready", "[0|1]", "toggle READY in the crew form", a =>
            {
                if (!TryFlow("ready", out var flow)) return null;
                bool ready = a.Count == 0 || a.Int(0, 1) != 0;
                flow.DevSetReady(ready);
                return ready ? "ready" : "not ready";
            });
            Command(console, "start", "", "host: start the run (everyone must be ready and connected)", _ =>
            {
                if (!TryFlow("start", out var flow)) return null;
                Run("start", async () =>
                {
                    await flow.DevStartRunAsync();
                    return "start requested: " + Status();
                });
                return "starting...";
            });
        }

        private bool TryFlow(string command, out GameFlow.LobbyFlowCoordinator flow)
        {
            flow = null;
            if (!Gate(command, requireServer: false)) return false;
            if (DevLaunchSettingsSO.BootedOffline)
            {
                Refuse(command, "booted with Offline Netcode: no lobby. Turn the flag off in DevLaunchSettings.");
                return false;
            }
            Bootstrapper boot = UnityEngine.Object.FindAnyObjectByType<Bootstrapper>();
            flow = boot != null ? boot.LobbyFlow : null;
            if (flow != null) return true;
            Refuse(command, "no LobbyFlowCoordinator (Bootstrapper missing or failed).");
            return false;
        }

        private void Run(string command, Func<UniTask<string>> action) => RunAsync(command, action).Forget();

        private async UniTaskVoid RunAsync(string command, Func<UniTask<string>> action)
        {
            try
            {
                Log($"{command}: {await action()}");
            }
            catch (Exception ex)
            {
                Debug.LogError($"[Cheats/{Title}] {command} failed: {ex}");
            }
        }
    }
}
