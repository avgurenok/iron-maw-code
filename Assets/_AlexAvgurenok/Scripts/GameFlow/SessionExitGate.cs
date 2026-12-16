namespace Avgurenok.GameFlow
{
    /// <summary>
    /// One way out of the Game scene at a time: the pause-menu leave, a forced session end and the lost-run return
    /// each load MainMenu, and two of them at once would load it twice.
    /// </summary>
    internal sealed class SessionExitGate
    {
        public bool IsBusy { get; private set; }

        public bool TryEnter()
        {
            if (IsBusy) return false;
            IsBusy = true;
            return true;
        }

        public void Exit() => IsBusy = false;
    }
}
