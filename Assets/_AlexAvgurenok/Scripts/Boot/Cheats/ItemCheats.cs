using Avgurenok.API;
using Avgurenok.Gameplay;
using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Boot.Cheats
{
    /// <summary>
    /// Spawns any HeldItemBase prefab from NetworkPrefabsLists in front of the local player. Host only.
    /// Names are case-insensitive, exact or a unique substring ("coal" matches CoalSmall if it is the only match).
    /// </summary>
    public class ItemCheats : CheatModule
    {
        public override string Title => "Items";
        public override string Prefix => "item";

        private List<NetworkObject> _prefabs;

        /// <summary>Names of all spawnable items.</summary>
        public IReadOnlyList<string> Names() => Prefabs().Select(p => p.name).ToList();

        /// <summary>Spawns count of prefabName 1.5 m in front of the local player. Returns the number spawned.</summary>
        public int Spawn(string prefabName, int count = 1)
        {
            if (!Gate(nameof(Spawn)) || !TryLocalPlayer(nameof(Spawn), out PlayerComponentsContainer player)) return 0;
            if (!TryResolve(prefabName, out NetworkObject prefab)) return 0;

            Transform root = player.Root;
            Vector3 origin = root.position + Vector3.up * 1.2f + root.forward * 1.5f;
            count = Mathf.Clamp(count, 1, 50);
            for (int i = 0; i < count; i++)
            {
                Vector3 jitter = new(UnityEngine.Random.Range(-0.4f, 0.4f), i * 0.25f, UnityEngine.Random.Range(-0.4f, 0.4f));
                NetworkObject instance = UnityEngine.Object.Instantiate(prefab, origin + jitter, root.rotation);
                instance.Spawn(destroyWithScene: true);
            }
            Log($"spawned {count}× {prefab.name}");
            return count;
        }

        /// <summary>
        /// Spawns prefabName at the target player and grants it through the server give path (no hold-E pickup, so Big
        /// items land in the hand at once). toPocket: pocket only; else hand (a Small hand item is stowed first).
        /// With no room the item stays at the player's feet, owned by them. Host only.
        /// </summary>
        public bool Give(string prefabName, string playerQuery = null, bool toPocket = false)
        {
            if (!Gate(nameof(Give)) || !TryResolve(prefabName, out NetworkObject prefab)) return false;
            if (!TryFindPlayer(playerQuery, out PlayerComponentsContainer player)) return false;
            if (player.HeldItems == null) { Refuse(nameof(Give), $"{Describe(player)} has no HeldItemController."); return false; }

            Transform root = player.Root;
            NetworkObject instance = UnityEngine.Object.Instantiate(prefab, root.position + Vector3.up * 1.2f, root.rotation);
            instance.Spawn(destroyWithScene: true);
            HeldItemBase item = instance.GetComponentInChildren<HeldItemBase>(true);
            if (item == null) { Refuse(nameof(Give), $"{prefab.name} has no HeldItemBase."); return false; }

            if (toPocket) player.HeldItems.Server_GiveToPocket(item);
            else player.HeldItems.Server_GiveToHand(item);
            Log($"gave {prefab.name} to {Describe(player)} ({(toPocket ? "pocket" : "hand")})");
            return true;
        }

        /// <summary>Players in session: index, clientId, nickname, local marker.</summary>
        public string PlayersList()
        {
            List<PlayerComponentsContainer> all = SortedPlayers();
            if (all.Count == 0) return "no players spawned";
            return string.Join("\n", all.Select((p, i) => $"#{i} {Describe(p)}{(p.IsLocalPlayer ? " (local)" : string.Empty)}"));
        }

        /// <summary>null/"me" = local; "#N" or "N" = index (if N is not a clientId); clientId; nickname substring.</summary>
        private bool TryFindPlayer(string query, out PlayerComponentsContainer player)
        {
            List<PlayerComponentsContainer> all = SortedPlayers();
            player = null;
            if (string.IsNullOrWhiteSpace(query) || query.Equals("me", StringComparison.OrdinalIgnoreCase))
            {
                player = LocalPlayer();
                if (player == null) Refuse(nameof(Give), "no local player spawned.");
                return player != null;
            }

            string digits = query.TrimStart('#');
            if (ulong.TryParse(digits, out ulong number))
            {
                if (!query.StartsWith("#")) player = all.FirstOrDefault(p => p.OwnerClientId == number);
                if (player == null && number < (ulong)all.Count) player = all[(int)number];
            }
            if (player == null)
            {
                List<PlayerComponentsContainer> byName = all
                    .Where(p => Nickname(p).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                if (byName.Count == 1) player = byName[0];
                else if (byName.Count > 1) { Refuse(nameof(Give), $"'{query}' matches several players:\n{PlayersList()}"); return false; }
            }
            if (player == null) Refuse(nameof(Give), $"no player '{query}'. Players:\n{PlayersList()}");
            return player != null;
        }

        private static List<PlayerComponentsContainer> SortedPlayers() =>
            AllPlayers().OrderBy(p => p.OwnerClientId).ToList();

        private static string Describe(PlayerComponentsContainer p) => $"client {p.OwnerClientId} '{Nickname(p)}'";

        private static string Nickname(PlayerComponentsContainer p)
        {
            if (!ServiceLocator.TryResolve(out IPlayerRegistry registry) || registry == null || !registry.IsActive) return "?";
            List<PlayerInfo> all = registry.AllPlayers;
            if (all == null) return "?";
            foreach (PlayerInfo info in all)
                if (info.ClientId == p.OwnerClientId) return info.Nickname.ToString();
            return "?";
        }

        /// <summary>Local player's hand, pockets and what the crosshair would interact with right now.</summary>
        public override string Status()
        {
            PlayerComponentsContainer p = LocalPlayer();
            if (p == null || p.HeldItems == null) return string.Empty;
            static string Name(HeldItemBase item) => item != null ? item.name : "-";
            string target = "-";
            if (p.InteractionPredictor != null)
            {
                IInteractable interactable = p.InteractionPredictor.Current.Interactable;
                if (interactable is Component c && c != null) target = c.name + (p.InteractionPredictor.IsTargetBlocked ? " (blocked)" : string.Empty);
            }
            return $"hand={Name(p.HeldItems.HandItem)} pockets L={Name(p.HeldItems.PocketItem(PocketSide.Left))} R={Name(p.HeldItems.PocketItem(PocketSide.Right))} B={Name(p.HeldItems.PocketItem(PocketSide.Back))} belt={(p.HeldItems.BeltEnabled ? Name(p.HeldItems.PocketItem(PocketSide.Belt)) : "off")} | interact target={target}";
        }

        /// <summary>Knife works at stations (skips the safe-zone refusal) for animation tuning.</summary>
        public bool KnifeAtStation
        {
            get => Knife.StationUseAllowed;
            set
            {
                if (value == Knife.StationUseAllowed || !Gate(nameof(KnifeAtStation))) return;
                Knife.StationUseAllowed = value;
                Log($"Knife at station {(value ? "ON" : "OFF")}");
            }
        }

        public override void RegisterCommands(CheatConsole console)
        {
            Command(console, "knifestation", "[on|off]", "knife usable inside the station safe zone",
                a => $"knifestation={KnifeAtStation = a.Bool(0, KnifeAtStation)}");
            Command(console, "players", string.Empty, "players in session (#index, clientId, nickname)", _ => PlayersList());
            Command(console, "give", "<name> [player|me|#idx|clientId] [hand|pocket]",
                "spawn an item straight into a player's hand (Big too, no hold) or pocket", a =>
            {
                bool pocket = a.Has(2) && a.String(2).Equals("pocket", StringComparison.OrdinalIgnoreCase);
                return Give(a.String(0), a.Has(1) ? a.String(1) : null, pocket) ? "given" : null;
            });
            Command(console, "list", string.Empty, "spawnable item prefabs", _ => string.Join(", ", Names()));
            Command(console, "spawn", "<name> [count]", "spawn items in front of the local player", a =>
            {
                int count = a.Has(1) ? a.Int(1) : 1;
                int spawned = Spawn(a.String(0), count);
                return spawned > 0 ? $"{spawned} spawned" : null;
            });
        }

        private bool TryResolve(string query, out NetworkObject prefab)
        {
            prefab = null;
            List<NetworkObject> all = Prefabs();
            prefab = all.FirstOrDefault(p => string.Equals(p.name, query, StringComparison.OrdinalIgnoreCase));
            if (prefab != null) return true;

            List<NetworkObject> partial = all.Where(p => p.name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (partial.Count == 1) { prefab = partial[0]; return true; }

            Refuse(nameof(Spawn), partial.Count == 0
                ? $"no item '{query}'. Known: {string.Join(", ", all.Select(p => p.name))}"
                : $"'{query}' is ambiguous: {string.Join(", ", partial.Select(p => p.name))}");
            return false;
        }

        private List<NetworkObject> Prefabs()
        {
            if (_prefabs != null && _prefabs.Count > 0) return _prefabs;
            _prefabs = new List<NetworkObject>();
            NetworkManager nm = NetworkManager.Singleton;
            if (nm == null) return _prefabs;

            foreach (NetworkPrefabsList list in nm.NetworkConfig.Prefabs.NetworkPrefabsLists)
                foreach (NetworkPrefab entry in list.PrefabList)
                    // A corpse without an owner and a death is meaningless; only PlayerHealth creates one.
                    if (entry.Prefab != null && entry.Prefab.GetComponentInChildren<HeldItemBase>(true) != null
                        && entry.Prefab.GetComponent<PlayerCorpse>() == null
                        && !_prefabs.Any(p => p.gameObject == entry.Prefab))
                        _prefabs.Add(entry.Prefab.GetComponent<NetworkObject>());
            _prefabs.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
            return _prefabs;
        }
    }
}
