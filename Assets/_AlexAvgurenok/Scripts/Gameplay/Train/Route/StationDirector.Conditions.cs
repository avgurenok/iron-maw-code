namespace Avgurenok.Gameplay
{
    /// <summary>Leg conditions as StationDirector reads them: the stop budget of a leg out of a station.</summary>
    public partial class StationDirector
    {
        /// <summary>Stop budget of the leg out of <paramref name="departedStation"/>: the route difficulty's.</summary>
        public float StopBudgetFor(int departedStation)
        {
            RouteDifficultySO difficulty = Difficulty;
            return difficulty != null ? difficulty.StopBudgetSeconds(departedStation) : 0f;
        }
    }
}
