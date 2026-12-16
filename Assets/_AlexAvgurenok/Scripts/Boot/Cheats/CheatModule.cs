using Avgurenok.API;
using Avgurenok.Gameplay;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Boot.Cheats
{
    /// <summary>
    /// One cheat area (restart, players, warmth, hunter...). A plain C# class owned by CheatManager that turns
    /// "I want X" into a call to the system's real server API, with no gameplay logic of its own.
    /// Shared Gate: refused in release builds, and refused for host-only commands when not the server.
    /// New area = new subclass + a property in CheatManager + a section in CheatManagerEditor.
    /// </summary>
    [System.Serializable]
    public abstract class CheatModule
    {
        /// <summary>Inspector section title and log prefix.</summary>
        public abstract string Title { get; }

        /// <summary>One status line for the inspector and CLI. Empty when there is nothing to report.</summary>
        public virtual string Status() => string.Empty;

        /// <summary>Text command prefix: "train" gives "train.fuel".</summary>
        public virtual string Prefix => Title.ToLowerInvariant();

        /// <summary>Registers the module's text commands with CheatConsole (via Command).</summary>
        public virtual void RegisterCommands(CheatConsole console) { }

        // Why the last command was refused (Gate/TryLocalPlayer), so the console does not print "ok" on refusal.
        private string _refusal;

        /// <summary>Registers "Prefix.name"; returns the gate refusal if any, otherwise run's output.</summary>
        protected void Command(CheatConsole console, string name, string usage, string help, System.Func<CheatConsole.Args, string> run) =>
            console.Add($"{Prefix}.{name}", usage, help, args =>
            {
                _refusal = null;
                string result = run(args);
                return _refusal != null ? "REFUSED: " + _refusal : result;
            });

        protected void Command(CheatConsole console, string name, string help, System.Action run) =>
            Command(console, name, string.Empty, help, _ => { run(); return null; });

        protected static bool IsServer => NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer;

        /// <summary>Check before any cheat. False means the refusal reason was already logged.</summary>
        protected bool Gate(string command, bool requireServer = true)
        {
            if (!CheatManager.CheatsAllowed)
            {
                Refuse(command, "cheats are disabled in release builds.");
                return false;
            }
            if (requireServer && !IsServer)
            {
                Refuse(command, "host only (not in Play Mode, or this machine is a client).");
                return false;
            }
            return true;
        }

        protected void Log(string message) => Debug.Log($"[Cheats/{Title}] {message}");

        /// <summary>Refuses a command: logs a warning and sets the console reply.</summary>
        protected void Refuse(string command, string reason)
        {
            _refusal = reason;
            Debug.LogWarning($"[Cheats/{Title}] {command}: {reason}");
        }

        /// <summary>All spawned players (every machine registers a container per player).</summary>
        protected static IEnumerable<PlayerComponentsContainer> AllPlayers()
        {
            if (!ServiceLocator.TryResolve(out IRuntimeRegistry registry)) yield break;
            foreach (PlayerComponentsContainer player in registry.GetAll<PlayerComponentsContainer>())
                if (player != null && player.IsSpawned) yield return player;
        }

        /// <summary>This machine's player; on the host, the host itself.</summary>
        protected static PlayerComponentsContainer LocalPlayer()
        {
            foreach (PlayerComponentsContainer player in AllPlayers())
                if (player.IsOwner && player.IsLocalPlayer) return player;
            return null;
        }

        protected bool TryLocalPlayer(string command, out PlayerComponentsContainer player)
        {
            player = LocalPlayer();
            if (player != null) return true;
            Refuse(command, "no local player spawned.");
            return false;
        }
    }
}
