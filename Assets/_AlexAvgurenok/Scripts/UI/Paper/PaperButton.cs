using Avgurenok.API;
using DG.Tweening;
using System;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Avgurenok.UI
{
    /// <summary>
    /// Hover/press feedback for a typed line on a paper sheet: a pointer mark appears in the margin,
    /// a highlighter bar runs behind the line and the line steps right. Press darkens the bar and sinks
    /// the line a pixel or two. Works on any Selectable (Button, Toggle, Slider, Dropdown, InputField).
    /// </summary>
    [RequireComponent(typeof(RectTransform))]
    public class PaperButton : MonoBehaviour,
        IPointerEnterHandler, IPointerExitHandler,
        IPointerDownHandler, IPointerUpHandler, IPointerClickHandler,
        ISelectHandler, IDeselectHandler
    {
        // 0.35 made a disabled bracket (SIGN OUT) unreadable under the retro dither; still clearly fainter than ink.
        private const float DisabledInkAlpha = 0.55f;

        [SerializeField] private Graphic _highlight;
        [Tooltip("Moves on hover/press. Usually the label; leave empty for controls that must not shift (sliders).")]
        [SerializeField] private RectTransform _shiftTarget;
        [Tooltip("Margin mark shown while hovered.")]
        [SerializeField] private Graphic _pointer;
        [Tooltip("Margin mark shown while NOT hovered (the pointer takes its place): says 'this line is a button' at rest.")]
        [SerializeField] private Graphic _idleMark;
        [Tooltip("Faded while the control is not interactable.")]
        [SerializeField] private Graphic[] _inkGraphics = Array.Empty<Graphic>();

        [Header("Colors (off = highlighter pen: clear at rest, PaperPalette.Marker when lit)")]
        [Tooltip("Primary actions: a solid face that is never clear (signal orange).")]
        [SerializeField] private bool _customColors;
        [SerializeField] private Color _idleColor = Color.clear;
        [SerializeField] private Color _litColor = Color.clear;
        [SerializeField] private Color _pressedColor = Color.clear;

        [Header("Motion")]
        [SerializeField] private float _hoverShift = 10f;
        [SerializeField] private float _pressSink = 2f;
        [SerializeField] private float _duration = 0.08f;

        [Header("Sound (clips live in MenuSoundsSO)")]
        [SerializeField] private bool _hoverSound = true;
        [SerializeField] private bool _clickSound = true;

        private readonly Lazy<IMenuSoundService> _sounds = new(() => ServiceLocator.Resolve<IMenuSoundService>());

        private Selectable _selectable;
        private Vector2 _restPosition;
        private Color[] _inkColors;
        private bool _hovered;
        private bool _selected;
        private bool _pressed;
        private bool _lastInteractable = true;
        private Tween _shiftTween;
        private Tween _highlightTween;

        public void Configure(Graphic highlight, RectTransform shiftTarget, Graphic pointer, Graphic[] ink)
        {
            _highlight = highlight;
            _shiftTarget = shiftTarget;
            _pointer = pointer;
            _inkGraphics = ink ?? Array.Empty<Graphic>();
        }

        /// <summary>Builder hook: a solid face (idle/lit/pressed) instead of the highlighter pen.</summary>
        public void ConfigureFace(Color idle, Color lit, Color pressed)
        {
            _customColors = true;
            _idleColor = idle;
            _litColor = lit;
            _pressedColor = pressed;
        }

        /// <summary>Builder hook: a mark shown at rest in the pointer's place.</summary>
        public void ConfigureIdleMark(Graphic mark) => _idleMark = mark;

        private Color IdleColor => _customColors ? _idleColor : Clear(PaperPalette.Marker);
        private Color LitColor => _customColors ? _litColor : PaperPalette.Marker;
        private Color PressedColor => _customColors ? _pressedColor : PaperPalette.MarkerPressed;

        private void Awake()
        {
            _selectable = GetComponent<Selectable>();
            if (_shiftTarget != null) _restPosition = _shiftTarget.anchoredPosition;
            _inkColors = new Color[_inkGraphics.Length];
            for (int i = 0; i < _inkGraphics.Length; i++) _inkColors[i] = _inkGraphics[i] != null ? _inkGraphics[i].color : Color.clear;
            ApplyIdle(instant: true);
        }

        private bool Interactable => isActiveAndEnabled && (_selectable == null || _selectable.IsInteractable());

        private void Update()
        {
            bool interactable = Interactable;
            if (interactable == _lastInteractable) return;
            _lastInteractable = interactable;
            ApplyInk(interactable);
            if (!interactable) ApplyIdle(instant: false);
        }

        public void OnPointerEnter(PointerEventData eventData)
        {
            _hovered = true;
            if (!Interactable) return;
            if (!_pressed) PlayHover(); // re-entering its own held press is not a new hover
            Apply();
        }

        public void OnPointerExit(PointerEventData eventData)
        {
            _hovered = false;
            Apply();
        }

        public void OnPointerDown(PointerEventData eventData)
        {
            if (eventData.button != PointerEventData.InputButton.Left || !Interactable) return;
            _pressed = true;
            // On press, not click: the Button's onClick can hide this very sheet before OnPointerClick runs here.
            if (_clickSound) _sounds.Value.Play(MenuSoundEvent.Click);
            Apply();
        }

        public void OnPointerUp(PointerEventData eventData)
        {
            _pressed = false;
            Apply();
        }

        public void OnPointerClick(PointerEventData eventData) { }

        public void OnSelect(BaseEventData eventData)
        {
            _selected = true;
            Apply();
        }

        public void OnDeselect(BaseEventData eventData)
        {
            _selected = false;
            Apply();
        }

        private void Apply()
        {
            if (!Interactable)
            {
                ApplyIdle(instant: false);
                return;
            }

            bool lit = _hovered || _selected || _pressed;
            SetHighlight(_pressed ? PressedColor : lit ? LitColor : IdleColor, instant: false);
            SetPointer(lit);
            Shift(new Vector2(lit ? _hoverShift : 0f, _pressed ? -_pressSink : 0f), instant: false);
        }

        private void ApplyIdle(bool instant)
        {
            SetHighlight(IdleColor, instant);
            SetPointer(false);
            Shift(Vector2.zero, instant);
        }

        private void SetHighlight(Color target, bool instant)
        {
            if (_highlight == null) return;
            _highlightTween?.Kill();
            if (instant) _highlight.color = target;
            else _highlightTween = _highlight.DOColor(target, _duration).SetUpdate(true);
        }

        private void SetPointer(bool visible)
        {
            if (_pointer != null) _pointer.enabled = visible;
            if (_idleMark != null) _idleMark.enabled = !visible;
        }

        private void Shift(Vector2 offset, bool instant)
        {
            if (_shiftTarget == null) return;
            _shiftTween?.Kill();
            Vector2 target = _restPosition + offset;
            if (instant) _shiftTarget.anchoredPosition = target;
            else _shiftTween = _shiftTarget.DOAnchorPos(target, _duration).SetEase(Ease.OutQuad).SetUpdate(true);
        }

        private void ApplyInk(bool interactable)
        {
            for (int i = 0; i < _inkGraphics.Length; i++)
            {
                if (_inkGraphics[i] == null) continue;
                Color c = _inkColors[i];
                _inkGraphics[i].color = interactable ? c : new Color(c.r, c.g, c.b, c.a * DisabledInkAlpha);
            }
        }

        private void PlayHover()
        {
            if (!_hoverSound) return;
            _sounds.Value.Play(MenuSoundEvent.Hover);
        }

        private static Color Clear(Color c) => new(c.r, c.g, c.b, 0f);

        private void OnDisable()
        {
            _hovered = _selected = _pressed = false;
            _shiftTween?.Kill();
            _highlightTween?.Kill();
            ApplyIdle(instant: true);
        }
    }
}
