using System;
using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The station's Route Advisory board (kit module Shop_AdvisoryBoard, local scenery on every machine). Shows the next
    /// leg's condition sheet and the static light-blue sheet from LegConditionDirector, and its localized title plate.
    /// Both sheets are pinned (not items): LMB reads one, a held RMB on the condition sheet asks the director for a paid
    /// reroll. A board at a station other than the director's current one stays blank.
    /// </summary>
    public class RouteAdvisoryBoard : MonoBehaviour, IRuntimable, IStationShopProp
    {
        private static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
        private const string Title = "ROUTE ADVISORY";
        private const int TitleColumns = 16;

        [SerializeField] private AdvisorySheetTarget _conditionSheet;
        [SerializeField] private AdvisorySheetTarget _staticSheet;
        [SerializeField] private MeshRenderer _titlePlate;
        [SerializeField] private PaperFontSO _font;
        [SerializeField] private Material _readingMaterial;
        [Tooltip("Sheet size in meters (matches the fax sheet, so the print stays 1 texel per frame pixel when read).")]
        [SerializeField] private Vector2 _sheetSize = new(0.34f, 0.48f);
        [SerializeField, Range(0.5f, 1.2f)] private float _readScreenFill = 0.94f;
        [SerializeField] private Color32 _plateColor = new(232, 222, 196, 255);
        [SerializeField] private Color32 _plateInk = new(34, 40, 52, 255);

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private RuntimeSlot<LegConditionDirector> _directorSlot;
        private LegConditionDirector _director;
        private Texture2D _conditionPrint, _staticPrint, _titlePrint;
        private MaterialPropertyBlock _block;
        // What the prints show, so a repeat Changed (or a language flip) redraws only what changed.
        private (int Index, int Station, int Rerolls, bool Locked, GameLanguage Language) _conditionShown = (-1, -1, -1, false, default);
        private (PaperContent Content, GameLanguage Language) _staticShown;
        private GameLanguage _titleLanguage = (GameLanguage)(-1);

        public int StationIndex { get; private set; } = -1;
        public LegConditionDirector Director => _director;
        public Vector3 ConditionSheetPosition => _conditionSheet != null ? _conditionSheet.transform.position : transform.position;
        public Texture ConditionPrint => _conditionPrint;
        public Texture StaticPrint => _staticPrint;
        /// <summary>The board shows this station's leg (a director exists and rolled for it).</summary>
        public bool IsLive => _director != null && _director.Station == StationIndex && StationIndex >= 0;

        public void Bind(StationSite site, ShopCategory category) => StationIndex = site != null ? site.Index : -1;

        private void OnEnable()
        {
            _registry.Value.Register(this);
            _directorSlot = _registry.Value.Slot<LegConditionDirector>().Bind(director =>
            {
                _director = director;
                director.Changed += Refresh;
                Refresh();
                return () =>
                {
                    director.Changed -= Refresh;
                    _director = null;
                    Refresh();
                };
            });
            Loc.Changed += Refresh;
            Refresh();
        }

        private void OnDisable()
        {
            Loc.Changed -= Refresh;
            _directorSlot?.Dispose();
            _directorSlot = null;
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister(this);
            AdvisoryReadingView.CloseIfSource(_conditionSheet);
            AdvisoryReadingView.CloseIfSource(_staticSheet);
        }

        private void OnDestroy()
        {
            if (_conditionPrint != null) Destroy(_conditionPrint);
            if (_staticPrint != null) Destroy(_staticPrint);
            if (_titlePrint != null) Destroy(_titlePrint);
        }

        /// <summary>Redraws what changed; hides the sheets while the board has nothing to show.</summary>
        public void Refresh()
        {
            if (this == null || _font == null) return;
            RefreshTitle();
            bool live = IsLive;
            if (_conditionSheet != null) _conditionSheet.SetShown(live);
            bool staticLive = live && _director.HasAdvisory;
            if (_staticSheet != null) _staticSheet.SetShown(staticLive);
            if (!live) return;

            LegConditionState s = _director.State;
            var wanted = (s.Index, (int)s.Station, (int)s.Rerolls, s.Locked, Loc.Current);
            if (wanted != _conditionShown)
            {
                _conditionShown = wanted;
                if (_conditionPrint != null) Destroy(_conditionPrint);
                _conditionPrint = PaperSheetArt.RenderCondition(_director.Current, s.Station, s.Rerolls, s.Locked, _font);
                Apply(_conditionSheet, _conditionPrint);
            }
            if (staticLive && (!_staticShown.Content.Equals(_director.Advisory) || _staticShown.Language != Loc.Current))
            {
                _staticShown = (_director.Advisory, Loc.Current);
                if (_staticPrint != null) Destroy(_staticPrint);
                _staticPrint = PaperSheetArt.Render(_director.Advisory, _font);
                Apply(_staticSheet, _staticPrint);
            }
        }

        private void RefreshTitle()
        {
            if (_titlePlate == null || _titleLanguage == Loc.Current) return;
            _titleLanguage = Loc.Current;
            if (_titlePrint != null) Destroy(_titlePrint);
            _titlePrint = PaperSheetArt.RenderLabel(Loc.T(Title), _font, TitleColumns, _plateColor, _plateInk);
            _block ??= new MaterialPropertyBlock();
            _titlePlate.GetPropertyBlock(_block);
            _block.SetTexture(BaseMapId, _titlePrint);
            _titlePlate.SetPropertyBlock(_block);
        }

        private void Apply(AdvisorySheetTarget sheet, Texture texture)
        {
            if (sheet == null || sheet.Renderer == null) return;
            _block ??= new MaterialPropertyBlock();
            sheet.Renderer.GetPropertyBlock(_block);
            _block.SetTexture(BaseMapId, texture);
            sheet.Renderer.SetPropertyBlock(_block);
        }

        public void Read(AdvisorySheetTarget sheet)
        {
            Texture print = sheet == _conditionSheet ? _conditionPrint : _staticPrint;
            AdvisoryReadingView.Open(sheet, print, _readingMaterial, _sheetSize, _readScreenFill);
        }

        public void RequestReroll()
        {
            if (_director != null) _director.Owner_RequestReroll(this);
        }

#if UNITY_EDITOR
        public void EditorSetup(AdvisorySheetTarget condition, AdvisorySheetTarget staticSheet, MeshRenderer title, PaperFontSO font,
            Material reading)
        {
            _conditionSheet = condition;
            _staticSheet = staticSheet;
            _titlePlate = title;
            _font = font;
            _readingMaterial = reading;
        }
#endif
    }
}
