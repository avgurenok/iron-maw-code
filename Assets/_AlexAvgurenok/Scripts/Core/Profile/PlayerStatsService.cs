using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Threading;
using Unity.Services.CloudSave;
using Unity.Services.CloudSave.Models;
using UnityEngine;

namespace Avgurenok.Core
{
    /// <summary>
    /// The contributor's statistics. Two stores on this device: the local record (bound to the local PlayerId) and the
    /// account cache (bound to the account name). Exactly one is live: the account's while signed in.
    /// Runs report deltas; the record is saved at most every SaveInterval seconds plus on every checkpoint, run end,
    /// focus loss and quit. Cloud sync is a merge (cloud + this device's progress since the last sync), so devices on
    /// one account add up. See IPlayerStatsService for the contract and StatsSeal for the sealing.
    /// </summary>
    public sealed partial class PlayerStatsService : IPlayerStatsService, IPlayerStatsAccountLink, IInitializable, IDisposable
    {
        private const string CloudKey = "stats";
        private const float SaveInterval = 10f;
        private const float SyncInterval = 120f;
        private const int RequestTimeoutSeconds = 20;
        private const int ConflictRetries = 3;
        // One report is about a second apart (8.5 m/s train); anything bigger is a glitch, not distance.
        private const double MaxMetersPerReport = 2000.0;

        private readonly StatsStore _localStore = new("Sv.L", "Sv.Lw", "local");
        private readonly Lazy<IPlayerLocalProfile> _profile = new(() => ServiceLocator.Resolve<IPlayerLocalProfile>());
        private readonly CancellationTokenSource _lifetime = new();

        private IAccountService _accounts;
        private IUserDataResetService _dataReset;
        private StatsRecord _record = StatsRecord.Fresh();
        private StatsStore _store;
        private string _binding;
        private bool _account;
        private RunTracker _run;
        private bool _dirty;
        private float _lastSave;
        private float _lastSync = float.NegativeInfinity;
        private bool _syncing;
        private bool _syncAgain;
        private bool _persistBroken;
        // Loaded on first use, not in Initialize: the local PlayerId (the seal binding) is only set once Persistent has woken.
        private bool _loaded;

        public bool IsInitialized { get; private set; }
        public PlayerStatsSnapshot Current
        {
            get
            {
                EnsureLoaded();
                return _record.ToSnapshot();
            }
        }

        public event Action Changed;

        public void Initialize()
        {
            if (IsInitialized) return;
            IsInitialized = true;

            if (ServiceLocator.TryResolve(out _accounts)) _accounts.OnChanged += HandleAccountChanged;
            if (ServiceLocator.TryResolve(out _dataReset)) _dataReset.OnLocalUserDataReset += HandleDataReset;
            Application.quitting += Flush;
            Application.focusChanged += HandleFocusChanged;
        }

        public void Dispose()
        {
            _lifetime.Cancel();
            _lifetime.Dispose();
            if (!IsInitialized) return;
            if (_accounts != null) _accounts.OnChanged -= HandleAccountChanged;
            if (_dataReset != null) _dataReset.OnLocalUserDataReset -= HandleDataReset;
            Application.quitting -= Flush;
            Application.focusChanged -= HandleFocusChanged;
            Flush();
        }

        // ─── Runs ──────────────────────────────────────────────────────────────

        public IRunTracker BeginRun(float startMeters, int startMoney = 0)
        {
            EnsureLoaded();
            _run?.End();
            _record.Runs += 1.0;
            _record.TotalDays += 1.0; // day one counts from the start, like a run closed at once
            Persist(force: true);
            RaiseChanged();
            return _run = new RunTracker(this, Mathf.Max(0f, startMeters), startMoney);
        }

        private void OnRunReport(RunTracker run, float meters, int daysReached, bool checkpoint)
        {
            if (run != _run || !float.IsFinite(meters)) return;

            double delta = Math.Max(0.0, meters - run.LastMeters);
            if (delta > MaxMetersPerReport)
            {
                Debug.LogWarning($"[{nameof(PlayerStatsService)}] A report jumped {delta:F0} m at once; credited {MaxMetersPerReport:F0} m.");
                delta = MaxMetersPerReport;
            }
            run.LastMeters = meters;

            // The record is the crew's run, not this machine's share: the locomotive's whole traveled distance.
            double runMeters = run.LastMeters;
            double days = Math.Max(1, daysReached);
            bool changed = delta > 0.0;
            if (days > run.DaysCredited)
            {
                _record.TotalDays += days - run.DaysCredited;
                run.DaysCredited = days;
                changed = true;
            }

            _record.TotalMeters += delta;
            if (runMeters > _record.BestRunMeters) { _record.BestRunMeters = runMeters; changed = true; }
            if (days > _record.LongestShiftDays) { _record.LongestShiftDays = days; changed = true; }

            if (!_record.IsSane())
            {
                DropTamperedMemory();
                return;
            }

            if (changed) _dirty = true;
            Persist(force: checkpoint);
            if (checkpoint) RequestSyncIfDue(force: false);
            if (changed) RaiseChanged();
        }

        private void OnMoneyReported(RunTracker run, int issuedTotal)
        {
            if (run != _run) return;
            double delta = Math.Max(0, issuedTotal - run.LastMoney);
            run.LastMoney = Math.Max(run.LastMoney, issuedTotal);
            if (delta <= 0.0) return;

            _record.TotalMoney += delta;
            double shift = run.LastMoney - run.StartMoney;
            if (shift > _record.BestShiftMoney) _record.BestShiftMoney = shift;
            if (!_record.IsSane())
            {
                DropTamperedMemory();
                return;
            }
            _dirty = true;
            Persist(force: false);
            RaiseChanged();
        }

        private void OnRunEnded(RunTracker run)
        {
            if (run != _run) return;
            _run = null;
            Persist(force: true);
            RequestSyncIfDue(force: true);
        }

        private void DropTamperedMemory()
        {
            Debug.LogWarning($"[{nameof(PlayerStatsService)}] The statistics in memory failed their check; they are reset to zero.");
            _run = null;
            _record = StatsRecord.Fresh();
            _dirty = true;
            Persist(force: true);
            RaiseChanged();
        }

        // ─── Storage ───────────────────────────────────────────────────────────

        private void EnsureLoaded()
        {
            if (_loaded) return;
            _loaded = true;
            LoadActive();
        }

        private void LoadActive()
        {
            try
            {
                _account = _accounts != null && _accounts.Mode == AccountMode.Online;
                _store = _account ? AccountStore() : _localStore;
                _binding = _account ? AccountBinding() : LocalBinding();
                if (string.IsNullOrEmpty(_binding)) throw new InvalidOperationException("The seal binding (local PlayerId) is not ready.");
                _record = _store.Load(_binding);
                if (_account) FoldLocalRecord();
                _persistBroken = false;
            }
            catch (Exception ex)
            {
                // Sealing needs HMAC/SHA-256; if the platform lacks it, play on in memory and never overwrite what is stored.
                Debug.LogError($"[{nameof(PlayerStatsService)}] The statistics store failed to load; they stay in memory only: {ex}");
                _record = StatsRecord.Fresh();
                _persistBroken = true;
            }
            RaiseChanged();
        }

        private void Persist(bool force)
        {
            if (!_dirty && !force) return;
            if (!force && Time.realtimeSinceStartup - _lastSave < SaveInterval) return;
            Save();
        }

        private void Save()
        {
            _dirty = false;
            _lastSave = Time.realtimeSinceStartup;
            if (_persistBroken) return;
            try
            {
                _store.Save(_record, _binding);
            }
            catch (Exception ex)
            {
                _persistBroken = true;
                Debug.LogError($"[{nameof(PlayerStatsService)}] The statistics could not be stored; they stay in memory only: {ex}");
            }
        }

        private void Flush()
        {
            if (!IsInitialized || !_dirty) return;
            Save();
        }

        private void HandleFocusChanged(bool focused)
        {
            if (!focused) Flush();
        }

        // One cache slot per account name, so switching accounts on a device never drops the unsynced progress of another.
        private static StatsStore AccountStore()
        {
            string tag = AccountSlotTag(AccountSessionMemory.Username.ToLowerInvariant());
            return new StatsStore("Sv.A" + tag, "Sv.W" + tag, "account");
        }

        private static string AccountSlotTag(string name)
        {
            uint hash = 2166136261u;
            foreach (char c in name) hash = unchecked((hash ^ c) * 16777619u);
            return hash.ToString("x8", System.Globalization.CultureInfo.InvariantCulture);
        }

        private string LocalBinding() => _profile.Value.PlayerId ?? string.Empty;
        private static string AccountBinding() => "acct:" + AccountSessionMemory.Username.ToLowerInvariant();

        /// <summary>Adds the unsynced local record to the account record, once (FoldedId), then empties the local store.</summary>
        private void FoldLocalRecord()
        {
            if (!_localStore.HasData) return;
            StatsRecord local = _localStore.Load(LocalBinding());
            if (!local.IsEmpty && local.Id != _record.FoldedId) _record.FoldIn(local);
            _store.Save(_record, _binding);
            _localStore.Clear();
        }

        // ─── Account link ──────────────────────────────────────────────────────

        public async UniTask EnterAccountAsync(CancellationToken ct = default)
        {
            EnsureLoaded();
            _run?.End();
            LoadActiveAccount();
            await SyncAsync(ct);
        }

        private void LoadActiveAccount()
        {
            _loaded = true;
            _account = true;
            _store = AccountStore();
            _binding = AccountBinding();
            _record = _store.Load(_binding);
            FoldLocalRecord();
            _persistBroken = false;
            RaiseChanged();
        }

        public void LeaveAccount()
        {
            EnsureLoaded();
            if (!_account) return;
            _run?.End();
            Flush();
            _account = false;
            _store = _localStore;
            _store.Clear();
            _binding = LocalBinding();
            _record = StatsRecord.Fresh();
            _dirty = true;
            Persist(force: true);
            RaiseChanged();
        }

        private void HandleAccountChanged()
        {
            // The session died on its own (token gone): the account's record stays cached, this device goes back to local.
            if (_loaded && _account && _accounts.Mode != AccountMode.Online) LeaveAccount();
        }

        private void HandleDataReset()
        {
            _run = null;
            _dirty = false;
            _loaded = false;
            RaiseChanged();
        }

        // ─── Reset ─────────────────────────────────────────────────────────────

        public async UniTask ResetAsync(bool keepWallet = true, CancellationToken ct = default)
        {
            EnsureLoaded();
            if (_run != null) throw new InvalidOperationException("The statistics cannot be reset during a run.");
            if (_syncing) throw new InvalidOperationException("The statistics are syncing. Try again in a moment.");

            _syncing = true; // keeps the background sync away while the cloud copy and the cache are rewritten
            try
            {
                // The Sovereign wallet (balance, bought items) is not statistics: it survives the reset (unless a dev wipe).
                StatsRecord reset = StatsRecord.Fresh();
                if (_account)
                {
                    // Take in every device's wallet first (throws when offline: no reset rather than a lost purchase).
                    if (keepWallet)
                    {
                        await SyncOnceAsync(_record, _store, _binding, ct);
                        reset.CopyWalletFrom(_record);
                        reset.SyncedSovDollars = reset.SovDollars;
                        reset.SyncedSovSpent = reset.SovSpent;
                    }
                    // No write lock: this overwrites whatever the cloud holds, on purpose.
                    var zero = new Dictionary<string, SaveItem>
                    {
                        { CloudKey, new SaveItem(StatsSeal.Seal(reset.Serialize(), _binding), null) },
                    };
                    await CloudSaveService.Instance.Data.Player.SaveAsync(zero)
                        .AsUniTask().Timeout(TimeSpan.FromSeconds(RequestTimeoutSeconds));
                    ct.ThrowIfCancellationRequested();
                }
                else if (keepWallet) reset.CopyWalletFrom(_record);

                _record = reset;
                _dirty = true;
                Persist(force: true);
                RaiseChanged();
                Debug.Log($"[{nameof(PlayerStatsService)}] Statistics reset{(keepWallet ? string.Empty : " with the Sovereign wallet")} ({(_account ? "account and cloud" : "local")}).");
            }
            finally
            {
                _syncing = false;
            }
        }

        // ─── Cloud merge ───────────────────────────────────────────────────────

        public async UniTask SyncAsync(CancellationToken ct = default)
        {
            EnsureLoaded();
            if (!_account) return;
            if (_syncing)
            {
                _syncAgain = true;
                return;
            }

            _syncing = true;
            try
            {
                do
                {
                    _syncAgain = false;
                    await SyncOnceAsync(_record, _store, _binding, ct);
                } while (_syncAgain && _account && !ct.IsCancellationRequested);
                _lastSync = Time.realtimeSinceStartup;
            }
            finally
            {
                _syncing = false;
            }
        }

        private void RequestSyncIfDue(bool force)
        {
            if (!_account || _syncing) return;
            if (!force && Time.realtimeSinceStartup - _lastSync < SyncInterval) return;
            SyncInBackgroundAsync(_lifetime.Token).Forget();
        }

        private async UniTaskVoid SyncInBackgroundAsync(CancellationToken ct)
        {
            try
            {
                await SyncAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex)
            {
                // The progress is safe in the account cache; the next sync carries it.
                _lastSync = Time.realtimeSinceStartup;
                Debug.LogWarning($"[{nameof(PlayerStatsService)}] Statistics not synced to Cloud Save: {ex}");
            }
        }

        private async UniTask SyncOnceAsync(StatsRecord record, StatsStore store, string binding, CancellationToken ct)
        {
            if (!ServiceLocator.TryResolve(out IAuthenticator authenticator))
                throw new InvalidOperationException("IAuthenticator is not registered.");
            await authenticator.EnsureServicesInitializedAsync(ct);

            for (int attempt = 0; attempt < ConflictRetries; attempt++)
            {
                var keys = new HashSet<string> { CloudKey };
                Dictionary<string, Item> items = await CloudSaveService.Instance.Data.Player.LoadAsync(keys)
                    .AsUniTask().Timeout(TimeSpan.FromSeconds(RequestTimeoutSeconds));
                ct.ThrowIfCancellationRequested();

                string writeLock = null;
                StatsRecord cloud = StatsRecord.Fresh();
                if (items != null && items.TryGetValue(CloudKey, out Item item))
                {
                    writeLock = item.WriteLock;
                    cloud = OpenCloud(item.Value.GetAs<string>(), binding);
                }

                StatsRecord snapshot = record.Clone();
                StatsRecord merged = Merge(cloud, snapshot);
                var save = new Dictionary<string, SaveItem>
                {
                    { CloudKey, new SaveItem(StatsSeal.Seal(merged.Serialize(), binding), writeLock) },
                };

                try
                {
                    await CloudSaveService.Instance.Data.Player.SaveAsync(save)
                        .AsUniTask().Timeout(TimeSpan.FromSeconds(RequestTimeoutSeconds));
                }
                catch (CloudSaveConflictException)
                {
                    continue;
                }

                ApplyMerged(record, snapshot, merged);
                if (!_persistBroken) store.Save(record, binding);
                if (ReferenceEquals(record, _record)) RaiseChanged();
                return;
            }

            throw new InvalidOperationException("Cloud Save kept answering the statistics with a write conflict.");
        }

        private static StatsRecord OpenCloud(string text, string binding)
        {
            switch (StatsSeal.Open(text, binding, out byte[] plain))
            {
                case SealOpenResult.Ok:
                    StatsRecord record = StatsRecord.Deserialize(plain);
                    if (record != null) return record;
                    break;
                case SealOpenResult.Missing:
                    return StatsRecord.Fresh();
            }
            Debug.LogWarning($"[{nameof(PlayerStatsService)}] The statistics in Cloud Save could not be read; they start from zero.");
            return StatsRecord.Fresh();
        }

        /// <summary>The cloud's numbers plus this device's progress since the last sync; maxima for best run and shift.</summary>
        internal static StatsRecord Merge(StatsRecord cloud, StatsRecord device)
        {
            StatsRecord merged = StatsRecord.Fresh();
            merged.BestRunMeters = Math.Max(cloud.BestRunMeters, device.BestRunMeters);
            merged.LongestShiftDays = Math.Max(cloud.LongestShiftDays, device.LongestShiftDays);
            merged.TotalMeters = cloud.TotalMeters + Math.Max(0.0, device.TotalMeters - device.SyncedTotalMeters);
            merged.Runs = cloud.Runs + Math.Max(0.0, device.Runs - device.SyncedRuns);
            merged.BestShiftMoney = Math.Max(cloud.BestShiftMoney, device.BestShiftMoney);
            merged.TotalDays = cloud.TotalDays + Math.Max(0.0, device.TotalDays - device.SyncedDays);
            merged.TotalMoney = Math.Max(cloud.TotalMoney + Math.Max(0.0, device.TotalMoney - device.SyncedMoney), merged.BestShiftMoney);
            merged.SovDollars = cloud.SovDollars + Math.Max(0.0, device.SovDollars - device.SyncedSovDollars);
            merged.SovSpent = cloud.SovSpent + Math.Max(0.0, device.SovSpent - device.SyncedSovSpent);
            merged.UnionOwned(cloud.Owned);
            merged.UnionOwned(device.Owned);
            return merged;
        }

        /// <summary>
        /// Takes in what other devices added, never lowers a number (the career only grows), and moves the sync baseline.
        /// Progress made while the request was in flight (record minus snapshot) stays above the new baseline.
        /// </summary>
        internal static void ApplyMerged(StatsRecord record, StatsRecord snapshot, StatsRecord merged)
        {
            record.TotalMeters += Math.Max(0.0, merged.TotalMeters - snapshot.TotalMeters);
            record.Runs += Math.Max(0.0, merged.Runs - snapshot.Runs);
            record.TotalDays += Math.Max(0.0, merged.TotalDays - snapshot.TotalDays);
            record.TotalMoney += Math.Max(0.0, merged.TotalMoney - snapshot.TotalMoney);
            record.BestRunMeters = Math.Max(record.BestRunMeters, merged.BestRunMeters);
            record.LongestShiftDays = Math.Max(record.LongestShiftDays, merged.LongestShiftDays);
            record.SyncedTotalMeters = merged.TotalMeters;
            record.SyncedRuns = merged.Runs;
            record.SyncedDays = merged.TotalDays;
            record.SyncedMoney = merged.TotalMoney;
            record.BestShiftMoney = Math.Max(record.BestShiftMoney, merged.BestShiftMoney);
            record.SovDollars += Math.Max(0.0, merged.SovDollars - snapshot.SovDollars);
            record.SovSpent += Math.Max(0.0, merged.SovSpent - snapshot.SovSpent);
            record.SyncedSovDollars = merged.SovDollars;
            record.SyncedSovSpent = merged.SovSpent;
            record.UnionOwned(merged.Owned);
        }

        private void RaiseChanged()
        {
            Changed?.Invoke();
            RaiseWalletEvents();
        }

        // ─── Run handle ────────────────────────────────────────────────────────

        private sealed class RunTracker : IRunTracker
        {
            private readonly PlayerStatsService _owner;
            private bool _ended;

            public float LastMeters;
            public double DaysCredited = 1.0;
            public int LastMoney;
            public readonly int StartMoney;

            public RunTracker(PlayerStatsService owner, float startMeters, int startMoney)
            {
                LastMoney = startMoney;
                StartMoney = startMoney;
                _owner = owner;
                LastMeters = startMeters;
            }

            public bool IsActive => !_ended;

            public void Report(float traveledMeters, int daysReached, bool checkpoint = false)
            {
                if (!_ended) _owner.OnRunReport(this, traveledMeters, daysReached, checkpoint);
            }

            public void ReportMoney(int issuedTotal)
            {
                if (!_ended) _owner.OnMoneyReported(this, issuedTotal);
            }

            public void End()
            {
                if (_ended) return;
                _ended = true;
                _owner.OnRunEnded(this);
            }
        }
    }
}
