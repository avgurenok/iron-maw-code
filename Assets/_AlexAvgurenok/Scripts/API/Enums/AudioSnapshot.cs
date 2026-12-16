namespace Avgurenok.API
{
    public enum AudioSnapshot
    {
        Clean = 0,
        Corrupted = 1,
        Critical = 2,

        Adrenalin = 3,
    }
    public static class AudioSnapshotKeys
    {
        public const string Clean = "Clean";
        public const string Corrupted = "Corrupted";
        public const string Critical = "Critical";
        public const string Adrenalin = "Adrenalin";
    }
}