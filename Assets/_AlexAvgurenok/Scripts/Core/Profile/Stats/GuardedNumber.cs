using System;

namespace Avgurenok.Core
{
    /// <summary>
    /// A number kept in memory masked with a key that changes on every write, next to a check word. A memory editor that
    /// finds and edits the raw field breaks the check: the read answers NaN and the record counts as tampered.
    /// Not a defense against someone who patches the code; it only stops casual scanners.
    /// </summary>
    internal struct GuardedNumber
    {
        private long _masked;
        private long _key;
        private long _check;

        public double Value
        {
            get => Verify() ? BitConverter.Int64BitsToDouble(_masked ^ _key) : double.NaN;
            set
            {
                _key = FreshKey();
                _masked = BitConverter.DoubleToInt64Bits(value) ^ _key;
                _check = Mix(_masked, _key);
            }
        }

        private bool Verify() => _check == Mix(_masked, _key);

        // A fresh struct reads 0: all three words are 0 and Mix(0, 0) is 0.
        private static long Mix(long masked, long key) => unchecked((masked * -7046029254386353131L + key) ^ (key >> 17));

        private static long FreshKey()
        {
            byte[] bytes = Guid.NewGuid().ToByteArray();
            return BitConverter.ToInt64(bytes, 0) | 1L;
        }
    }
}
