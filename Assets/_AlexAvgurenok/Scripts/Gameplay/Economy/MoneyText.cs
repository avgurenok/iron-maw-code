using System.Globalization;

namespace Avgurenok.Gameplay
{
    /// <summary>The one way money is printed: "$12", "-$5". Language-neutral, so no Loc key.</summary>
    public static class MoneyText
    {
        public static string Format(long amount) =>
            (amount < 0 ? "-$" : "$") + System.Math.Abs(amount).ToString(CultureInfo.InvariantCulture);
    }
}
