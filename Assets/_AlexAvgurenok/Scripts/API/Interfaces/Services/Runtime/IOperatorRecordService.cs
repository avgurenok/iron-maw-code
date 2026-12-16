namespace Avgurenok.API
{
    /// <summary>How the previous consignment order was closed. Values are appended only. 📋</summary>
    public enum ConsignmentOutcome
    {
        Unknown = 0,
        Delivered = 1,
        Lost = 2,
        Voided = 3,
        Interrupted = 4,
    }

    /// <summary>
    /// Persistent operator record — the meta layer the terminal reads on boot. 📇
    /// Intentionally read-only here: the terminal reports the record, it never writes it.
    /// Not registered yet; HelloCommandSO resolves it optionally and prints "NO ENTRIES"
    /// until a real (local or cloud-backed) implementation is registered at boot.
    /// </summary>
    public interface IOperatorRecordService : IService
    {
        /// <summary>Institute grade, already formatted for print (e.g. "DRIVER, 2nd CLASS").</summary>
        string GradeTitle { get; }

        int ConsignmentsDelivered { get; }
        float TotalLineDistanceKm { get; }
        float LongestOrderKm { get; }

        /// <summary>Outcome of the order closed most recently. Unknown on a cold start.</summary>
        ConsignmentOutcome LastOutcome { get; }
    }
}