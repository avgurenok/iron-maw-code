using System.Collections.Generic;

namespace Avgurenok.API
{
    /// <summary>Why the whole crew lost the run. Sent over the network as a byte: append only.</summary>
    public enum CrewLossCause : byte
    {
        None,
        /// <summary>Every contributor died between two Repositories; the Carrier was left with no one aboard.</summary>
        CrewLost,
        /// <summary>The Persecutor devoured the Carrier and pulled in whoever was left.</summary>
        CarrierDevoured,
    }

    /// <summary>One crew member's line in the report: name and how the shift ended for them.</summary>
    public readonly struct ShiftReportCrewLine
    {
        public string Name { get; }
        public string Fate { get; }
        public bool IsLocal { get; }

        public ShiftReportCrewLine(string name, string fate, bool isLocal)
        {
            Name = name;
            Fate = fate;
            IsLocal = isLocal;
        }
    }

    /// <summary>
    /// The paper the contributor gets back in the main menu after a lost run. Built on each machine from its own
    /// replicated view the moment the host ends the run; the statistics behind it are already saved by then.
    /// </summary>
    public sealed class ShiftReport
    {
        public int IncidentNumber { get; set; }
        public CrewLossCause TeamCause { get; set; }
        /// <summary>Personal cause of death, already worded for the paper.</summary>
        public string PersonalFate { get; set; }
        /// <summary>False when the run never left its first station: no shift was recorded and the longest distance did not move.</summary>
        public bool ShiftRecorded { get; set; }
        public int DaysWorked { get; set; }
        public double Meters { get; set; }
        public int LastRepository { get; set; }
        public double Seconds { get; set; }
        public int MoneyIssued { get; set; }
        /// <summary>Sovereigns this contributor's account earned during the run.</summary>
        public int SovereignsEarned { get; set; }
        /// <summary>This run beat the contributor's longest distance: the new record and the one it replaced (meters).</summary>
        public bool NewRecord { get; set; }
        public double RecordMeters { get; set; }
        public double PreviousRecordMeters { get; set; }
        public List<ShiftReportCrewLine> Crew { get; } = new();
    }
}
