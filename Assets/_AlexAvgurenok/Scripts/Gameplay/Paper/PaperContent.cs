using System;
using Unity.Collections;
using Unity.Netcode;

namespace Avgurenok.Gameplay
{
    /// <summary>What a sheet says. Sent as a byte: append only.</summary>
    public enum PaperKind : byte
    {
        Blank,
        /// <summary>Printed on arrival: how the leg just finished went.</summary>
        LegReport,
        /// <summary>Printed once docked: what the next leg asks for.</summary>
        Dispatch,
        /// <summary>Printed on a button press: one big symbol or a rude word.</summary>
        Doodle,
        /// <summary>Handed to every player at game start: the rules and the controls. Pages turn locally (LMB while reading).</summary>
        Manual,
        /// <summary>The contributor's personal card (name, MAX record, career numbers), issued at game start as the second item.</summary>
        Card,
        /// <summary>A ghost's handwritten text fed through the fax (PaperSheetArt.SanitizeNote limits).</summary>
        Note,
        /// <summary>Printed once, a moment into the run at the first station: the shift goal and what to do right now.</summary>
        Briefing,
        /// <summary>A landmark trash trail note: Note text on bright signal paper that reads against snow.</summary>
        TrailNote,
        /// <summary>Follows the dispatch: the next leg's weather and surroundings, the real hidden per-leg levers.</summary>
        Conditions,
        /// <summary>Follows the dispatch: one Institute requisition for the next leg (RequisitionDirector), on signal paper.</summary>
        Requisition,
        /// <summary>The Route Advisory board's static sheet (LegAdvisorySheet): the Conditions numbers plus distance and route time.</summary>
        Advisory,
    }

    /// <summary>
    /// The career numbers a player reports for the card at game start (the owner sends them, the server builds the
    /// sheet and fills the name and hair color from the synced registry). Counted in whole units.
    /// </summary>
    public struct CardStats : INetworkSerializable
    {
        public int Meters;
        public int Shifts;
        public int Days;
        public int LongestDays;
        public int Money;
        /// <summary>Furthest single run, in meters.</summary>
        public int BestMeters;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref Meters);
            serializer.SerializeValue(ref Shifts);
            serializer.SerializeValue(ref Days);
            serializer.SerializeValue(ref LongestDays);
            serializer.SerializeValue(ref Money);
            serializer.SerializeValue(ref BestMeters);
        }
    }

    /// <summary>
    /// The whole print of a sheet, as numbers. Every machine draws the same texture from it
    /// (<see cref="PaperSheetArt"/>), so the text costs a few bytes on the wire and can never change after printing.
    /// The server fills it; field meaning depends on <see cref="Kind"/>.
    /// </summary>
    public struct PaperContent : INetworkSerializable, IEquatable<PaperContent>
    {
        public PaperKind Kind;
        /// <summary>Printer job that produced the sheet; 0 = not printed by a printer.</summary>
        public uint JobId;
        /// <summary>Print defects and the doodle pick.</summary>
        public int Seed;
        /// <summary>LegReport: arrival station. Dispatch: departure station.</summary>
        public short Station;
        /// <summary>LegReport: actual leg time. Dispatch: scheduled leg time.</summary>
        public int Seconds;
        /// <summary>Dispatch: distance to the next station.</summary>
        public int Meters;
        /// <summary>LegReport: operator deaths on the leg.</summary>
        public short Deaths;
        /// <summary>Conditions: outside temperature.</summary>
        public short TemperatureF;
        /// <summary>Conditions: 0 = nothing behind the train, otherwise a hint variant about the persecutor.</summary>
        public byte Rear;
        /// <summary>Doodle: >= 0 symbol index, &lt; 0 word index (~Doodle).</summary>
        public short Doodle;

        // LegReport and Dispatch only (serialized only for those kinds): Remnant payout terms in percent, penalties positive.
        // LegReport: what this arrival pays. Dispatch: what the next one pays if deathless (Death/Other/Total unused).
        public short RateStreak;
        public short RateStreakPct;
        public short RateTotalPct;

        // Card only (serialized only for that kind): the player and the frozen career numbers at issue time.
        public FixedString64Bytes CardName;
        /// <summary>Hair color palette index, -1 when unknown.</summary>
        public short CardHair;
        public int CardMeters;
        public int CardShifts;
        public int CardDays;
        public int CardLongestDays;
        public int CardMoney;
        public int CardBestMeters;

        // LegReport only (serialized only for that kind): money fined on the leg, for deaths and the emergency crate.
        public int LegFines;
        public int EmergencyFine;

        // Dispatch only (serialized only for that kind).
        /// <summary>Money issued to the crew this shift.</summary>
        public int Money;
        /// <summary>Payout rate in force at this Repository, percent.</summary>
        public short PayoutPct;
        /// <summary>Next Repository's prices over base, percent.</summary>
        public short PricePct;

        // Conditions only (serialized only for that kind): next leg levers over base, percent or steps.
        public short ChillPct;
        public short DrainPct;
        public short YieldPct;
        /// <summary>Stop budget of the leg: time off the train the schedule allows, seconds.</summary>
        public short StopSeconds;
        /// <summary>Landmarks this much farther from the line than on the first legs, meters.</summary>
        public short SiteExtraMeters;
        /// <summary>0 low .. 3 severe.</summary>
        public byte Threat;

        // Requisition only (serialized only for that kind); Station = the Repository index that takes the items,
        // Money = bonus money, RateTotalPct = permanent rate bonus.
        public RequisitionType ReqType;
        public byte ReqCount;
        public byte ReqPreset;
        /// <summary>English Remnant name (translated when drawn).</summary>
        public FixedString32Bytes ReqItem;

        /// <summary>Note only (serialized only for that kind): the sanitized text.</summary>
        public FixedString512Bytes NoteText;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref Kind);
            serializer.SerializeValue(ref JobId);
            serializer.SerializeValue(ref Seed);
            serializer.SerializeValue(ref Station);
            serializer.SerializeValue(ref Seconds);
            serializer.SerializeValue(ref Meters);
            serializer.SerializeValue(ref Deaths);
            serializer.SerializeValue(ref TemperatureF);
            serializer.SerializeValue(ref Rear);
            serializer.SerializeValue(ref Doodle);

            if (Kind is PaperKind.LegReport or PaperKind.Dispatch or PaperKind.Requisition)
            {
                serializer.SerializeValue(ref RateStreak);
                serializer.SerializeValue(ref RateStreakPct);
                serializer.SerializeValue(ref RateTotalPct);
            }
            if (Kind == PaperKind.LegReport)
            {
                serializer.SerializeValue(ref LegFines);
                serializer.SerializeValue(ref EmergencyFine);
            }
            if (Kind == PaperKind.Requisition)
            {
                serializer.SerializeValue(ref ReqType);
                serializer.SerializeValue(ref ReqCount);
                serializer.SerializeValue(ref ReqPreset);
                serializer.SerializeValue(ref ReqItem);
            }
            if (Kind is PaperKind.Dispatch or PaperKind.Requisition)
            {
                serializer.SerializeValue(ref Money);
                serializer.SerializeValue(ref PayoutPct);
                serializer.SerializeValue(ref PricePct);
            }
            if (Kind is PaperKind.Conditions or PaperKind.Advisory)
            {
                serializer.SerializeValue(ref ChillPct);
                serializer.SerializeValue(ref DrainPct);
                serializer.SerializeValue(ref YieldPct);
                serializer.SerializeValue(ref StopSeconds);
                serializer.SerializeValue(ref SiteExtraMeters);
                serializer.SerializeValue(ref Threat);
            }
            if (Kind is PaperKind.Note or PaperKind.TrailNote) serializer.SerializeValue(ref NoteText);
            if (Kind != PaperKind.Card) return;
            serializer.SerializeValue(ref CardName);
            serializer.SerializeValue(ref CardHair);
            serializer.SerializeValue(ref CardMeters);
            serializer.SerializeValue(ref CardShifts);
            serializer.SerializeValue(ref CardDays);
            serializer.SerializeValue(ref CardLongestDays);
            serializer.SerializeValue(ref CardMoney);
            serializer.SerializeValue(ref CardBestMeters);
        }

        public bool Equals(PaperContent other) =>
            Kind == other.Kind && JobId == other.JobId && Seed == other.Seed && Station == other.Station
            && Seconds == other.Seconds && Meters == other.Meters
            && Deaths == other.Deaths && TemperatureF == other.TemperatureF && Rear == other.Rear && Doodle == other.Doodle
            && RateStreak == other.RateStreak && RateStreakPct == other.RateStreakPct
            && RateTotalPct == other.RateTotalPct
            && CardName.Equals(other.CardName) && CardHair == other.CardHair && CardMeters == other.CardMeters && CardShifts == other.CardShifts
            && CardDays == other.CardDays && CardLongestDays == other.CardLongestDays && CardMoney == other.CardMoney
            && CardBestMeters == other.CardBestMeters && NoteText.Equals(other.NoteText)
            && LegFines == other.LegFines && EmergencyFine == other.EmergencyFine
            && Money == other.Money && PayoutPct == other.PayoutPct && PricePct == other.PricePct
            && ChillPct == other.ChillPct && DrainPct == other.DrainPct && YieldPct == other.YieldPct
            && StopSeconds == other.StopSeconds && SiteExtraMeters == other.SiteExtraMeters && Threat == other.Threat
            && ReqType == other.ReqType && ReqCount == other.ReqCount && ReqPreset == other.ReqPreset && ReqItem.Equals(other.ReqItem);

        public override bool Equals(object obj) => obj is PaperContent other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(Kind, JobId, Seed, Station, Seconds, Meters, Deaths);
    }
}
