using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using Random = UnityEngine.Random;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// When the loading screen clears, every player gets a sheet in hand, already raised before the eyes: at station 0
    /// the assignment (leg 0 steps, then the controls; the fax prints the manual), else the contributor manual
    /// (LMB turns the page, then puts it away).
    /// Replaces the old loading-screen briefing nobody could read in time. Right after it the player gets the personal
    /// contributor card as the second item, always into a pocket (the manual always goes to the hand). The owner
    /// reports its career numbers in the same request; the server fills name and hair color from the synced
    /// registry and freezes everything into the sheet's content, which then reaches every machine through the
    /// sheet's own NetworkVariable. Then the worn outfit's start items (OutfitPerks.StartItem, e.g. BrickRed's cigarette
    /// pack) into pockets; dev Skip Intro / No Intro Manual skip only the sheets. Once per player object (= once per run:
    /// an in-place restart spawns new players; a revive does not).
    /// </summary>
    public class IntroManualIssuer : NetworkBehaviour
    {
        [SerializeField, RequiredValue] private PaperSheet _sheetPrefab;
        [Tooltip("Skip Intro or No Intro Manual (dev) skips the manual.")]
        [SerializeField, RequiredValue] private DevLaunchSettingsSO _devLaunchSettings;
        [Tooltip("Beat after the screen starts to clear (not after it is clear), so the sheet arrives while the fade is still going.")]
        [SerializeField, Min(0f)] private float _delayAfterIntro = 0.6f;
        [Tooltip("Give up waiting for the loading screen after this long (Game scene opened directly, no intro).")]
        [SerializeField, Min(1f)] private float _introTimeout = 90f;
        [Tooltip("Where the sheet spawns before it is equipped, relative to the player root.")]
        [SerializeField] private Vector3 _spawnOffset = new(0f, 1.3f, 0.4f);

        private const float EquipWaitSeconds = 3f;

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private bool _issued;

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            // The dev flags skip only the two sheets; outfit start items (OutfitPerks) still come.
            if (IsOwner) WaitForIntroThenAsk(!_devLaunchSettings.SkipIntro && !_devLaunchSettings.NoIntroManual).Forget();
        }

        private async UniTaskVoid WaitForIntroThenAsk(bool withPaper)
        {
            var ct = destroyCancellationToken;
            bool canceled;
            if (!_devLaunchSettings.SkipIntro)
            {
                float deadline = Time.realtimeSinceStartup + _introTimeout;
                canceled = await UniTask.WaitUntil(IntroFinished(deadline), cancellationToken: ct).SuppressCancellationThrow();
                if (canceled) return;
            }
            canceled = await UniTask.Delay(TimeSpan.FromSeconds(_delayAfterIntro), true, cancellationToken: ct).SuppressCancellationThrow();
            if (canceled || !IsSpawned) return;
            RequestManualRpc(withPaper ? BuildCardStats() : default, withPaper);
        }

        private static CardStats BuildCardStats()
        {
            if (!ServiceLocator.TryResolve(out IPlayerStatsService stats)) return default;
            PlayerStatsSnapshot s = stats.Current;
            return new CardStats
            {
                Meters = (int)Math.Min(s.TotalMeters, int.MaxValue),
                Shifts = (int)Math.Min(s.Runs, int.MaxValue),
                Days = (int)Math.Min(s.TotalDays, int.MaxValue),
                LongestDays = s.LongestShiftDays,
                Money = (int)Math.Min(s.TotalMoney, int.MaxValue),
                BestMeters = (int)Math.Min(s.BestRunMeters, int.MaxValue),
            };
        }

        private Func<bool> IntroFinished(float deadline) => () =>
            Time.realtimeSinceStartup > deadline
            || (_registry.Value.TryGetFirst(out LoadingScreenController loading) && (loading.IsFadingIn || loading.IsSequenceCompleted));

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        private void RequestManualRpc(CardStats stats, bool withPaper)
        {
            if (_issued) return;
            _issued = true;

            Transform root = transform;
            Vector3 position = root.TransformPoint(_spawnOffset);
            HeldItemController held = PlayerComponentsContainer.Of(this).HeldItems;
            if (withPaper) IssuePaper(held, root, position, stats);
            IssueOutfitItems(held, position, root.rotation);
        }

        /// <summary>
        /// Server: the worn outfit's start items (BrickRed: a cigarette pack), into pockets after the two sheets.
        /// The outfit is the server's synced copy; the owner wrote it on spawn, seconds before this request.
        /// </summary>
        private void IssueOutfitItems(HeldItemController held, Vector3 position, Quaternion rotation)
        {
            PlayerOutfitSync outfit = PlayerComponentsContainer.Of(this).Outfit;
            if (outfit == null) return;
            foreach (HeldItemBase prefab in outfit.Perks.StartItems)
            {
                if (prefab == null) continue;
                HeldItemBase item = Instantiate(prefab, position, rotation);
                item.NetworkObject.Spawn(destroyWithScene: true);
                item.Server_ReleaseAsFreshSpawn(Vector3.zero, Vector3.zero); // same as the sheets: rides the train at once
                held.Server_GiveToPocket(item);
                Debug.Log($"[{nameof(IntroManualIssuer)}] Player {OwnerClientId}: outfit start item {prefab.name} issued.", this);
            }
        }

        private void IssuePaper(HeldItemController held, Transform root, Vector3 position, CardStats stats)
        {
            // A run starting docked at station 0 hands out the assignment sheet (leg 0 steps + controls) and the fax
            // prints the manual; a dev start further down the line gets the manual itself (its steps would be wrong there).
            bool firstStop = _registry.Value.TryGetFirst(out StationDirector stations)
                             && stations.StationIndex == 0 && stations.Phase == StationPhase.Docked;
            var content = firstStop
                ? new PaperContent { Kind = PaperKind.Briefing, Station = 0, Seed = Random.Range(1, int.MaxValue) }
                : new PaperContent { Kind = PaperKind.Manual, Seed = Random.Range(1, int.MaxValue) };
            // GetComponent, not .NetworkObject: on an unspawned prefab the NetworkBehaviour property is null.
            PaperSheet sheet = PaperSheet.Server_Spawn(_sheetPrefab.GetComponent<NetworkObject>(), position, root.rotation, content, Vector3.zero);
            if (sheet == null) return;

            held.Server_GiveToHand(sheet);
            Debug.Log($"[{nameof(IntroManualIssuer)}] Player {OwnerClientId}: {content.Kind} sheet issued.", this);
            ManualIssuedRpc(sheet.NetworkObject);

            IssueCard(held, position, root.rotation, stats);
        }

        private void IssueCard(HeldItemController held, Vector3 position, Quaternion rotation, CardStats stats)
        {
            var content = new PaperContent
            {
                Kind = PaperKind.Card,
                Seed = Random.Range(1, int.MaxValue),
                CardName = new FixedString64Bytes("CONTRIBUTOR"),
                CardHair = -1,
                CardMeters = Math.Max(0, stats.Meters),
                CardShifts = Math.Max(0, stats.Shifts),
                CardDays = Math.Max(0, stats.Days),
                CardLongestDays = Math.Max(0, stats.LongestDays),
                CardMoney = Math.Max(0, stats.Money),
                CardBestMeters = Math.Max(0, stats.BestMeters),
            };
            // The name and hair come from the host's registry, never from the client's say-so.
            if (ServiceLocator.TryResolve(out IPlayerRegistry registry) && registry.IsActive
                && registry.TryResolve(OwnerClientId, out PlayerInfo info))
            {
                if (!info.Nickname.IsEmpty) content.CardName = info.Nickname;
                if (info.HasHairColor) content.CardHair = info.HairColor;
            }

            PaperSheet card = PaperSheet.Server_Spawn(_sheetPrefab.GetComponent<NetworkObject>(), position, rotation, content, Vector3.zero);
            if (card != null) held.Server_GiveToPocket(card);
        }

        [Rpc(SendTo.Owner, InvokePermission = RpcInvokePermission.Server)]
        private void ManualIssuedRpc(NetworkObjectReference sheetRef) => RaiseWhenInHand(sheetRef).Forget();

        private async UniTaskVoid RaiseWhenInHand(NetworkObjectReference sheetRef)
        {
            float deadline = Time.time + EquipWaitSeconds;
            PaperSheet sheet = null;
            bool canceled = await UniTask.WaitUntil(() =>
            {
                if (sheet == null && sheetRef.TryGet(out NetworkObject netObj)) netObj.TryGetComponent(out sheet);
                return (sheet != null && sheet.IsOwner && sheet.CurrentSlot.Value == HeldSlot.InHand) || Time.time > deadline;
            }, cancellationToken: destroyCancellationToken).SuppressCancellationThrow();

            if (!canceled && sheet != null) sheet.Owner_OpenForReading();
        }
    }
}
