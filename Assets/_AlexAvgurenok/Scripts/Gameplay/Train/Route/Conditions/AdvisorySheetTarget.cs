using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// One pinned sheet of the Route Advisory board: the aim target (a thin box on the item layer), its caption and
    /// controls line. LMB or E reads it; on the condition sheet a held RMB asks for a reroll (price in the caption).
    /// </summary>
    public class AdvisorySheetTarget : MonoBehaviour, IInteractable, IPointerInteractable, IAimCaption, IInteractionPrompt
    {
        private const string PromptRead = "LMB  READ";
        private const string PromptReroll = "LMB  READ     HOLD RMB  REVISE";

        [SerializeField] private RouteAdvisoryBoard _board;
        [SerializeField] private MeshRenderer _renderer;
        [SerializeField] private bool _isCondition;

        private Renderer[] _outline;
        private Collider _collider;

        public MeshRenderer Renderer => _renderer;
        public bool IsCondition => _isCondition;

        private LegConditionDirector Director => _board != null ? _board.Director : null;
        private bool Shown => _renderer != null && _renderer.enabled;
        // While a sheet is read up close, nothing of the board talks over it (caption, controls line, outline).
        private bool Quiet => PointerCapture.ReadingOpen;

        // Above loose items, below doors and cab controls (like shop goods).
        public int Priority => 2;
        public bool CanInteract => Shown;
        public bool TakesPointer => Shown;

        public float PointerSecondaryHoldSeconds =>
            _isCondition && Shown && Director != null && (Director.CanReroll || Director.IsRevisionRefused) && Director.Settings != null
                ? Director.Settings.RerollHoldSeconds : 0f;

        string IInteractionPrompt.InteractionPrompt => !Shown || Quiet ? null : PointerSecondaryHoldSeconds > 0f ? PromptReroll : PromptRead;

        public string AimCaption
        {
            get
            {
                LegConditionDirector d = Director;
                if (!Shown || Quiet || d == null) return null;
                if (!_isCondition)
                    return Loc.F("LEG {0}  REPOSITORY {1:000}>{2:000}", d.Station + 1,
                        PaperSheetArt.RepositoryNumber(d.Station), PaperSheetArt.RepositoryNumber(d.Station + 1));
                LegConditionSO c = d.Current;
                string title = c != null ? Loc.T(c.Title) : string.Empty;
                if (d.IsRevisionRefused) return $"{title}\n{Loc.F("LEG {0}: NOT SUBJECT TO REVISION", d.Station + 1)}";
                if (!d.CanReroll) return $"{title}\n{Loc.T("FINAL")}";
                return $"{title}\n{Loc.F("REVISION {0}", MoneyText.Format(d.RerollPrice))}";
            }
        }

        private void Awake()
        {
            _collider = GetComponent<Collider>();
            _outline = _renderer != null ? new Renderer[] { _renderer } : System.Array.Empty<Renderer>();
        }

        public void SetShown(bool shown)
        {
            if (_renderer != null && _renderer.enabled != shown) _renderer.enabled = shown;
            if (_collider == null) _collider = GetComponent<Collider>();
            if (_collider != null && _collider.enabled != shown) _collider.enabled = shown;
            if (!shown) AdvisoryReadingView.CloseIfSource(this);
        }

        public void Interact()
        {
            if (_board != null) _board.Read(this);
        }

        public void PointerPrimary()
        {
            if (_board != null) _board.Read(this);
        }

        public void PointerSecondaryCompleted()
        {
            if (_isCondition && _board != null) _board.RequestReroll();
        }

        Renderer[] IHighlightable.GetOutlineRenderers() =>
            Quiet ? System.Array.Empty<Renderer>() : _outline ??= _renderer != null ? new Renderer[] { _renderer } : System.Array.Empty<Renderer>();

#if UNITY_EDITOR
        public void EditorSetup(RouteAdvisoryBoard board, MeshRenderer renderer, bool isCondition)
        {
            _board = board;
            _renderer = renderer;
            _isCondition = isCondition;
        }
#endif
    }
}
