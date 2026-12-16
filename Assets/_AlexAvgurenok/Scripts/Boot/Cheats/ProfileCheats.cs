using Avgurenok.API;
using Avgurenok.Gameplay;
using Cysharp.Threading.Tasks;
using System.Collections.Generic;

namespace Avgurenok.Boot.Cheats
{
    /// <summary>
    /// The local user's own record: wipe everything as for a fresh install, or just drop the name.
    /// Main menu only, outside a lobby: a live session would keep running under the old identity.
    /// </summary>
    public class ProfileCheats : CheatModule
    {
        public override string Title => "Profile";

        /// <summary>Full wipe: every local key (name, ids, settings, sign-in token), then every remote eraser.</summary>
        public void Reset()
        {
            if (!Gate(nameof(Reset), requireServer: false) || !OutsideSession(nameof(Reset))) return;
            if (!ServiceLocator.TryResolve(out IUserDataResetService reset))
            {
                Refuse(nameof(Reset), "IUserDataResetService is not registered.");
                return;
            }

            reset.ResetLocalData();
            Log("local data wiped; next launch signs in as a new player");
            ResetRemoteAsync(reset).Forget();
        }

        /// <summary>
        /// Shop-testing wipe: statistics, Sovereign balance, bought items and the saved outfit back to a first day
        /// (account: the Cloud Save copy too). Sign-in, name, ids and settings stay.
        /// </summary>
        public void Wipe()
        {
            if (!Gate(nameof(Wipe), requireServer: false) || !OutsideSession(nameof(Wipe))) return;
            if (!ServiceLocator.TryResolve(out IPlayerStatsService stats))
            {
                Refuse(nameof(Wipe), "IPlayerStatsService is not registered.");
                return;
            }
            WipeAsync(stats).Forget();
        }

        private async UniTaskVoid WipeAsync(IPlayerStatsService stats)
        {
            try
            {
                await stats.ResetAsync(keepWallet: false);
                ServiceLocator.Resolve<IPlayerInfoWriteService>().SetOutfit(default);
                Log(ServiceLocator.TryResolve(out ISovereignWallet w) && w.IsInitialized
                    ? $"profile wiped (sign-in kept): {MetaCheats.Describe(w)}" : "profile wiped (sign-in kept)");
            }
            catch (System.Exception e)
            {
                UnityEngine.Debug.LogError($"[{nameof(ProfileCheats)}] profile.wipe failed (nothing changed if offline or syncing): {e}");
            }
        }

        /// <summary>Drops only the name and its signature, keeping ids and settings.</summary>
        public void Unsign()
        {
            if (!Gate(nameof(Unsign), requireServer: false) || !OutsideSession(nameof(Unsign))) return;
            ServiceLocator.Resolve<IPlayerInfoWriteService>().RelieveOperator();
            Log("name removed");
        }

        public override string Status()
        {
            if (!ServiceLocator.TryResolve(out IPlayerLocalProfile profile)) return string.Empty;
            PlayerComponentsContainer player = LocalPlayer();
            PlayerOutfitSync sync = player != null ? player.Outfit : null;
            PlayerHealth health = player != null ? player.Health : null;
            string hp = health != null && health.IsSpawned ? $" hp={health.Health}/{health.MaxHealth}" : string.Empty;
            string worn = sync != null && sync.IsSpawned
                ? $" worn={sync.Current} tex={sync.Appearance.BodyTextureName} perks=[{sync.Perks}]{hp}" : string.Empty;
            string wallet = ServiceLocator.TryResolve(out ISovereignWallet w) && w.IsInitialized ? " " + MetaCheats.Describe(w) : string.Empty;
            return $"name={profile.Nickname} signed={profile.HasSignature} outfit={profile.Outfit}{worn}{wallet}";
        }

        public override void RegisterCommands(CheatConsole console)
        {
            Command(console, "reset", "wipe all local user data (name, ids, settings) and run remote erasers", Reset);
            Command(console, "wipe", "shop testing: zero statistics, Sovereigns, bought items and the outfit (account: cloud copy too); sign-in and name stay", Wipe);
            Command(console, "unsign", "remove only the player name (the menu asks for a new one)", Unsign);
            Command(console, "outfit", "[uniform] [boots] [face]", "set the saved outfit by catalog index (no args: list the catalog); refused unless every piece is owned (meta.own); a spawned local player re-dresses on every client", a =>
            {
                if (!ServiceLocator.TryResolve(out IPlayerLocalProfile profile)) { Refuse("outfit", "no IPlayerLocalProfile."); return null; }
                OutfitCatalogSO catalog = OutfitCatalog();
                if (a.Count == 0) return $"wearing {profile.Outfit}; catalog: {ListCatalog(catalog)}";
                PlayerOutfit current = profile.Outfit;
                var outfit = new PlayerOutfit((byte)a.Float(0, current.Uniform), (byte)a.Float(1, current.Boots), (byte)a.Float(2, current.Face));
                ServiceLocator.Resolve<IPlayerInfoWriteService>().SetOutfit(outfit);
                if (profile.Outfit != outfit) return $"REFUSED {outfit} (not owned, see meta.own / meta.buy); wearing {profile.Outfit}";
                return catalog != null ? $"{outfit} = {catalog.Describe(outfit)}" : outfit.ToString();
            });
        }

        // The catalog travels on the player's appearance; outside a run there is no player and the list stays unknown.
        private static OutfitCatalogSO OutfitCatalog() => LocalPlayer()?.Outfit?.Appearance.Catalog;

        private static string ListCatalog(OutfitCatalogSO catalog)
        {
            if (catalog == null) return "(no local player)";
            var parts = new List<string>();
            foreach (OutfitSlot slot in new[] { OutfitSlot.Uniform, OutfitSlot.Boots, OutfitSlot.Face })
            {
                IReadOnlyList<OutfitPieceSO> pieces = catalog.Of(slot);
                var ids = new List<string>();
                for (int i = 0; i < pieces.Count; i++) ids.Add($"{i}={pieces[i]?.Id}");
                parts.Add($"{slot}: {(ids.Count == 0 ? "-" : string.Join(", ", ids))}");
            }
            return string.Join("; ", parts);
        }

        private async UniTaskVoid ResetRemoteAsync(IUserDataResetService reset)
        {
            IReadOnlyList<string> report = await reset.ResetRemoteDataAsync();
            Log(report.Count == 0 ? "no remote user data stores registered" : string.Join("; ", report));
        }

        private bool OutsideSession(string command)
        {
            if (ServiceLocator.TryResolve(out ILobbyReadService lobby) && lobby.SessionState != LobbySessionState.Idle)
            {
                Refuse(command, "leave the crew or the run first (main menu only).");
                return false;
            }
            return true;
        }
    }
}
