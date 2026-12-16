using Avgurenok.API;
using System;
using System.Collections.Generic;
using System.IO;

namespace Avgurenok.Core
{
    /// <summary>
    /// One set of statistics plus the bookkeeping that keeps it honest across devices. Every number is guarded in memory.
    /// Merging rules: totals and run counts are additive, the best run and the longest shift are maxima.
    /// For an account record, SyncedTotal / SyncedRuns are what Cloud Save held at the last sync: only the part above them
    /// is pushed, so two devices on one account add up instead of overwriting each other.
    /// Sovereign wallet (format 5): credited dollars and spent Sovereigns are additive like the totals (Synced* baselines),
    /// the owned piece Ids are a grow-only set (merge = union). Balance = floor(SovDollars / 10) - SovSpent.
    /// </summary>
    internal sealed class StatsRecord
    {
        private const byte FormatVersion = 5;
        // Nothing real comes near these; a bigger number is an edit.
        private const double MaxMeters = 1e10;
        private const double MaxRuns = 1e8;
        private const double MaxDays = 1e6;
        private const double MaxMoney = 1e10;
        private const double MaxSovereigns = 1e9;
        private const int MaxOwned = 256;
        private const int MaxIdLength = 64;

        private GuardedNumber _total;
        private GuardedNumber _runs;
        private GuardedNumber _best;
        private GuardedNumber _longest;
        private GuardedNumber _syncedTotal;
        private GuardedNumber _syncedRuns;
        private GuardedNumber _days;
        private GuardedNumber _syncedDays;
        private GuardedNumber _money;
        private GuardedNumber _syncedMoney;
        private GuardedNumber _bestShiftMoney;
        private GuardedNumber _sovDollars;
        private GuardedNumber _syncedSovDollars;
        private GuardedNumber _sovSpent;
        private GuardedNumber _syncedSovSpent;
        private readonly HashSet<string> _owned = new(StringComparer.Ordinal);

        /// <summary>Random identity of this record; a local record folded into an account is remembered by it.</summary>
        public long Id { get; private set; }

        /// <summary>Id of the local record already folded into this one (0 = none), so a crash never folds it twice.</summary>
        public long FoldedId { get; set; }

        /// <summary>Counts every save; the witness copy must carry the same number.</summary>
        public long Seq { get; set; }

        public double TotalMeters { get => _total.Value; set => _total.Value = value; }
        public double Runs { get => _runs.Value; set => _runs.Value = value; }
        public double BestRunMeters { get => _best.Value; set => _best.Value = value; }
        public double LongestShiftDays { get => _longest.Value; set => _longest.Value = value; }
        public double SyncedTotalMeters { get => _syncedTotal.Value; set => _syncedTotal.Value = value; }
        public double SyncedRuns { get => _syncedRuns.Value; set => _syncedRuns.Value = value; }
        /// <summary>Days worked over all runs: every run adds the days it reached (a run that stops on day 3 adds 3).</summary>
        public double TotalDays { get => _days.Value; set => _days.Value = value; }
        public double SyncedDays { get => _syncedDays.Value; set => _syncedDays.Value = value; }
        /// <summary>Money the altar issued to the crew while this contributor was aboard, over all runs.</summary>
        public double TotalMoney { get => _money.Value; set => _money.Value = value; }
        public double SyncedMoney { get => _syncedMoney.Value; set => _syncedMoney.Value = value; }
        /// <summary>Most money issued in one run while this contributor was aboard.</summary>
        public double BestShiftMoney { get => _bestShiftMoney.Value; set => _bestShiftMoney.Value = value; }
        /// <summary>Altar dollars credited toward Sovereigns (only the ones that count), over all runs and devices.</summary>
        public double SovDollars { get => _sovDollars.Value; set => _sovDollars.Value = value; }
        public double SyncedSovDollars { get => _syncedSovDollars.Value; set => _syncedSovDollars.Value = value; }
        /// <summary>Sovereigns spent, over all purchases and devices.</summary>
        public double SovSpent { get => _sovSpent.Value; set => _sovSpent.Value = value; }
        public double SyncedSovSpent { get => _syncedSovSpent.Value; set => _syncedSovSpent.Value = value; }
        /// <summary>Bought outfit piece Ids. Grow-only across devices (a cloud merge is a union).</summary>
        public IReadOnlyCollection<string> Owned => _owned;

        public long SovBalance => SovereignRules.SovereignsIn(SovDollars) - (long)SovSpent;

        public bool Owns(string id) => id != null && _owned.Contains(id);

        /// <summary>False for a bad Id or a full set.</summary>
        public bool AddOwned(string id)
        {
            if (!IsValidId(id) || _owned.Count >= MaxOwned) return false;
            _owned.Add(id);
            return true;
        }

        public bool RemoveOwned(string id) => id != null && _owned.Remove(id);
        public void ClearOwned() => _owned.Clear();

        public void UnionOwned(IEnumerable<string> ids)
        {
            foreach (string id in ids) AddOwned(id);
        }

        private static bool IsValidId(string id) => !string.IsNullOrEmpty(id) && id.Length <= MaxIdLength;

        public bool IsEmpty => TotalMeters <= 0.0 && Runs <= 0.0 && BestRunMeters <= 0.0 && LongestShiftDays <= 0.0 && TotalDays <= 0.0 && TotalMoney <= 0.0 && BestShiftMoney <= 0.0 && SovDollars <= 0.0 && SovSpent <= 0.0 && _owned.Count == 0;

        public static StatsRecord Fresh() => new() { Id = NewId() };

        public PlayerStatsSnapshot ToSnapshot() =>
            new(TotalMeters, (long)Runs, BestRunMeters, (int)Math.Min(LongestShiftDays, int.MaxValue), (long)TotalDays, (long)TotalMoney, (long)BestShiftMoney);

        public StatsRecord Clone()
        {
            var copy = new StatsRecord { Id = Id, FoldedId = FoldedId, Seq = Seq };
            copy.CopyValuesFrom(this);
            return copy;
        }

        private void CopyValuesFrom(StatsRecord other)
        {
            TotalMeters = other.TotalMeters;
            Runs = other.Runs;
            BestRunMeters = other.BestRunMeters;
            LongestShiftDays = other.LongestShiftDays;
            SyncedTotalMeters = other.SyncedTotalMeters;
            SyncedRuns = other.SyncedRuns;
            TotalDays = other.TotalDays;
            SyncedDays = other.SyncedDays;
            TotalMoney = other.TotalMoney;
            SyncedMoney = other.SyncedMoney;
            BestShiftMoney = other.BestShiftMoney;
            CopyWalletFrom(other);
            SyncedSovDollars = other.SyncedSovDollars;
            SyncedSovSpent = other.SyncedSovSpent;
        }

        /// <summary>Copies the wallet (dollars, spent, owned), not its sync baselines.</summary>
        public void CopyWalletFrom(StatsRecord other)
        {
            SovDollars = other.SovDollars;
            SovSpent = other.SovSpent;
            _owned.Clear();
            _owned.UnionWith(other._owned);
        }

        /// <summary>Adds a record that never reached the cloud (a local record) to this one.</summary>
        public void FoldIn(StatsRecord other)
        {
            TotalMeters += other.TotalMeters;
            Runs += other.Runs;
            BestRunMeters = Math.Max(BestRunMeters, other.BestRunMeters);
            LongestShiftDays = Math.Max(LongestShiftDays, other.LongestShiftDays);
            TotalDays += other.TotalDays;
            TotalMoney += other.TotalMoney;
            BestShiftMoney = Math.Max(BestShiftMoney, other.BestShiftMoney);
            SovDollars += other.SovDollars;
            SovSpent += other.SovSpent;
            UnionOwned(other._owned);
            FoldedId = other.Id;
        }

        /// <summary>False when a guarded word was edited or a value is impossible: the caller discards the record.</summary>
        public bool IsSane()
        {
            double[] all = { TotalMeters, Runs, BestRunMeters, LongestShiftDays, SyncedTotalMeters, SyncedRuns, TotalDays, SyncedDays, TotalMoney, SyncedMoney, BestShiftMoney,
                SovDollars, SyncedSovDollars, SovSpent, SyncedSovSpent };
            foreach (double v in all)
                if (double.IsNaN(v) || double.IsInfinity(v) || v < 0.0) return false;

            // The sync baselines cannot be ahead of the career.
            return TotalMeters <= MaxMeters && Runs <= MaxRuns && LongestShiftDays <= MaxDays
                   && BestRunMeters <= MaxMeters // not <= TotalMeters: a late joiner holds the crew's whole run as its record
                   && SyncedTotalMeters <= TotalMeters + 1.0 && SyncedRuns <= Runs
                   && TotalDays <= MaxDays && SyncedDays <= TotalDays
                   && TotalMoney <= MaxMoney && SyncedMoney <= TotalMoney && BestShiftMoney <= TotalMoney + 1.0
                   // Not SovSpent <= earned: offline purchases on two devices of one account may overlap after a merge.
                   && SovDollars <= MaxMoney && SyncedSovDollars <= SovDollars
                   && SovSpent <= MaxSovereigns && SyncedSovSpent <= SovSpent
                   && _owned.Count <= MaxOwned;
        }

        // ─── Serialization (the plain bytes that get sealed) ───────────────────

        public byte[] Serialize()
        {
            using var stream = new MemoryStream(96);
            using (var w = new BinaryWriter(stream))
            {
                w.Write(FormatVersion);
                w.Write(Id);
                w.Write(FoldedId);
                w.Write(Seq);
                w.Write(TotalMeters);
                w.Write(Runs);
                w.Write(BestRunMeters);
                w.Write(LongestShiftDays);
                w.Write(SyncedTotalMeters);
                w.Write(SyncedRuns);
                w.Write(TotalDays);
                w.Write(SyncedDays);
                w.Write(TotalMoney);
                w.Write(SyncedMoney);
                w.Write(BestShiftMoney);
                w.Write(SovDollars);
                w.Write(SyncedSovDollars);
                w.Write(SovSpent);
                w.Write(SyncedSovSpent);
                w.Write(_owned.Count);
                var ids = new List<string>(_owned);
                ids.Sort(StringComparer.Ordinal);
                foreach (string id in ids) w.Write(id);
            }
            return stream.ToArray();
        }

        /// <summary>Null for bytes that are not a record of a known format (never thrown: callers treat it as tampering).</summary>
        public static StatsRecord Deserialize(byte[] bytes)
        {
            try
            {
                using var r = new BinaryReader(new MemoryStream(bytes, writable: false));
                byte version = r.ReadByte();
                if (version < 1 || version > FormatVersion) return null;
                var rec = new StatsRecord
                {
                    Id = r.ReadInt64(),
                    FoldedId = r.ReadInt64(),
                    Seq = r.ReadInt64(),
                    TotalMeters = r.ReadDouble(),
                    Runs = r.ReadDouble(),
                    BestRunMeters = r.ReadDouble(),
                    LongestShiftDays = r.ReadDouble(),
                    SyncedTotalMeters = r.ReadDouble(),
                    SyncedRuns = r.ReadDouble(),
                };
                if (version >= 2)
                {
                    rec.TotalDays = r.ReadDouble();
                    rec.SyncedDays = r.ReadDouble();
                }
                if (version >= 3)
                {
                    rec.TotalMoney = r.ReadDouble();
                    rec.SyncedMoney = r.ReadDouble();
                }
                if (version >= 4) rec.BestShiftMoney = r.ReadDouble();
                if (version >= 5)
                {
                    rec.SovDollars = r.ReadDouble();
                    rec.SyncedSovDollars = r.ReadDouble();
                    rec.SovSpent = r.ReadDouble();
                    rec.SyncedSovSpent = r.ReadDouble();
                    int count = r.ReadInt32();
                    if (count < 0 || count > MaxOwned) return null;
                    for (int i = 0; i < count; i++)
                        if (!rec.AddOwned(r.ReadString())) return null;
                }
                if (version < 2)
                {
                    // Version 1 had no day count: the longest shift is the least it can have been.
                    rec.TotalDays = rec.LongestShiftDays;
                }
                return r.BaseStream.Position == r.BaseStream.Length && rec.IsSane() ? rec : null;
            }
            catch (EndOfStreamException)
            {
                return null;
            }
        }

        private static long NewId() => BitConverter.ToInt64(Guid.NewGuid().ToByteArray(), 0) | 1L;
    }
}
