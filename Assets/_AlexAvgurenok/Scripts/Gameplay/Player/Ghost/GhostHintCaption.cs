using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Top-right block with the ghost's own keys and their cooldowns, plus one line on the carry grip. Same look as
    /// ContributorNotice, its own line. Built by PlayerGhost for the local owner while it is a ghost. The horn and the
    /// printer are not listed: E on them is found by looking. While spectating the block shrinks to the keys that still
    /// work, narrow enough to clear the top-center watch line.
    /// </summary>
    public class GhostHintCaption : ContributorNotice
    {
        private static readonly Vector2 CornerMargin = new(5f, 5f);

        // Fixed widths so the block doesn't jump while seconds tick: cooldowns right-aligned at the end.
        private const int Width = 20;
        private const int SpectateWidth = 14;

        private PlayerGhost _ghost;
        private string _text;
        private int _teleport = -1, _note = -1, _shiftEnds = -1;
        private bool _spectating;

        protected override Vector2 ScreenAnchor => new(1f, 1f);
        // While spectating the block drops below the top-center watch line, so the two never read as one row.
        private static readonly Vector2 SpectateMargin = new(5f, 30f);

        protected override Vector2 EdgeMargin => _spectating ? SpectateMargin : CornerMargin;

        public void Bind(PlayerGhost ghost) => _ghost = ghost;

        protected override void Update()
        {
            if (_ghost != null && _ghost.IsGhost && !_ghost.IsWritingNote) Show(BuildText());
            base.Update();
        }

        // Rebuilt only when a cooldown second ticks over or the mode flips: the line re-rasterizes on every text change.
        private string BuildText()
        {
            int teleport = _ghost.Owner_SecondsLeft(GhostAction.Teleport);
            int note = _ghost.Owner_SecondsLeft(GhostAction.Note);
            bool spectating = _ghost.IsSpectating;
            int shiftEnds = _ghost.ShiftEndsSecondsLeft;
            if (_text != null && teleport == _teleport && note == _note && spectating == _spectating && shiftEnds == _shiftEnds)
                return _text;

            _teleport = teleport;
            _note = note;
            _spectating = spectating;
            _shiftEnds = shiftEnds;
            // Nobody alive: the run closes when this runs out unless the Carrier docks or a coffin is used.
            string countdown = shiftEnds > 0 ? Line(Loc.T("SHIFT ENDS"), shiftEnds, spectating ? SpectateWidth : Width) : "";
            // No header while spectating: the block must stay narrow enough to clear the top-center watch line.
            _text = countdown + (spectating
                ? Line(Loc.T("U  BACK"), 0, SpectateWidth)
                  + Line(Loc.T("P  NOTE"), note, SpectateWidth).TrimEnd('\n')
                : Loc.T("NOT ON RECORD") + "\n"
                  + Line(Loc.T("T  RETURN"), teleport, Width)
                  + Line(Loc.T("P  NOTE"), note, Width)
                  + Line(Loc.T("U  WATCH"), 0, Width)
                  + Line(Loc.T("G  THROW"), 0, Width)
                  + Loc.T("CARRYING DRAINS RING"));
            return _text;
        }

        private static string Line(string text, int seconds, int width)
        {
            string tail = seconds > 0 ? Loc.F("{0}S", seconds) : "";
            return text + new string(' ', Mathf.Max(1, width - text.Length - tail.Length)) + tail + "\n";
        }
    }
}
