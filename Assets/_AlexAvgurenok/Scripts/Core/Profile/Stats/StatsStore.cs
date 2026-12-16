using System;
using System.IO;
using UnityEngine;

namespace Avgurenok.Core
{
    /// <summary>
    /// A statistics record in PlayerPrefs, under two keys: the sealed record and a sealed witness (seq, id, total).
    /// Both must open and agree, so restoring one of them from a backup, swapping in a record from another slot or
    /// deleting one key reads as tampering. Tampered or unreadable data is dropped for a fresh zero record (never thrown).
    /// The binding string ties a blob to its owner: the local PlayerId, or "acct:" + the account name.
    /// </summary>
    internal sealed class StatsStore
    {
        private readonly string _recordKey;
        private readonly string _witnessKey;
        private readonly string _label;

        public StatsStore(string recordKey, string witnessKey, string label)
        {
            _recordKey = recordKey;
            _witnessKey = witnessKey;
            _label = label;
        }

        public bool HasData => PlayerPrefs.HasKey(_recordKey) || PlayerPrefs.HasKey(_witnessKey);

        /// <summary>Zero (fresh) record when nothing is stored; a LogWarning and a zero record when the data is not valid.</summary>
        public StatsRecord Load(string binding)
        {
            string text = PlayerPrefs.GetString(_recordKey, string.Empty);
            string witnessText = PlayerPrefs.GetString(_witnessKey, string.Empty);
            if (text.Length == 0 && witnessText.Length == 0) return StatsRecord.Fresh();

            StatsRecord record = Read(text, witnessText, binding, out string problem);
            if (record != null) return record;

            Debug.LogWarning($"[{nameof(StatsStore)}] The {_label} statistics could not be read ({problem}); they start from zero.");
            return StatsRecord.Fresh();
        }

        public void Save(StatsRecord record, string binding)
        {
            record.Seq++;
            PlayerPrefs.SetString(_recordKey, StatsSeal.Seal(record.Serialize(), binding));
            PlayerPrefs.SetString(_witnessKey, StatsSeal.Seal(Witness(record), binding + "|w"));
            PlayerPrefs.Save();
        }

        public void Clear()
        {
            PlayerPrefs.DeleteKey(_recordKey);
            PlayerPrefs.DeleteKey(_witnessKey);
            PlayerPrefs.Save();
        }

        private static StatsRecord Read(string text, string witnessText, string binding, out string problem)
        {
            problem = null;
            if (StatsSeal.Open(text, binding, out byte[] plain) != SealOpenResult.Ok) { problem = "record seal"; return null; }
            if (StatsSeal.Open(witnessText, binding + "|w", out byte[] witness) != SealOpenResult.Ok) { problem = "witness seal"; return null; }

            StatsRecord record = StatsRecord.Deserialize(plain);
            if (record == null) { problem = "record content"; return null; }

            using var r = new BinaryReader(new MemoryStream(witness, writable: false));
            try
            {
                if (r.ReadInt64() != record.Seq || r.ReadInt64() != record.Id || r.ReadInt64() != BitConverter.DoubleToInt64Bits(record.TotalMeters))
                {
                    problem = "witness mismatch";
                    return null;
                }
            }
            catch (EndOfStreamException)
            {
                problem = "witness content";
                return null;
            }
            return record;
        }

        private static byte[] Witness(StatsRecord record)
        {
            using var stream = new MemoryStream(24);
            using (var w = new BinaryWriter(stream))
            {
                w.Write(record.Seq);
                w.Write(record.Id);
                w.Write(BitConverter.DoubleToInt64Bits(record.TotalMeters));
            }
            return stream.ToArray();
        }
    }
}
