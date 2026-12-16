using Avgurenok.API;
using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.UI
{
    /// <summary>
    /// Hair color slip: the whole 8-bit palette (256 swatches). Opens on the current color, a click marks a swatch with
    /// a frame, SAVE writes it to the profile, CLOSE (or Esc) leaves it as it was.
    /// </summary>
    public class HairColorUIPanel : UIPanel
    {
        [Tooltip("One per palette index, in index order. The builder lays them out; colors are set here.")]
        [SerializeField, RequiredValue] private Image[] _cellFills;
        [SerializeField, RequiredValue] private Image[] _cellFrames;
        [SerializeField, RequiredValue] private Button[] _cellButtons;
        [SerializeField, RequiredValue] private Image _previewFill;
        [SerializeField, RequiredValue] private TMP_Text _previewLabel;
        [SerializeField, RequiredValue] private Button _saveButton;
        [SerializeField, RequiredValue] private Button _closeButton;

        private readonly Lazy<IPlayerLocalProfile> _profile = new(() => ServiceLocator.Resolve<IPlayerLocalProfile>());
        private readonly Lazy<IPlayerInfoWriteService> _writer = new(() => ServiceLocator.Resolve<IPlayerInfoWriteService>());

        private int _selected = -1;

        protected override void OnInitialize()
        {
            if (_cellFills.Length != HairPalette.Count || _cellFrames.Length != HairPalette.Count || _cellButtons.Length != HairPalette.Count)
            {
                Debug.LogError($"[{nameof(HairColorUIPanel)}] The slip needs {HairPalette.Count} swatches; rebuild the paper menus.", this);
                return;
            }

            for (int i = 0; i < HairPalette.Count; i++)
            {
                int index = i;
                _cellFills[i].color = HairPalette.ColorOf((byte)i);
                _cellButtons[i].onClick.AddListener(() => Select(index));
            }
            _saveButton.onClick.AddListener(Save);
            _closeButton.onClick.AddListener(RequestClose);
        }

        private void OnDestroy()
        {
            if (_cellButtons != null)
                foreach (Button button in _cellButtons)
                    if (button != null) button.onClick.RemoveAllListeners();
            if (_saveButton != null) _saveButton.onClick.RemoveAllListeners();
            if (_closeButton != null) _closeButton.onClick.RemoveAllListeners();
        }

        public override void HandleOpen()
        {
            base.HandleOpen();
            Select(_profile.Value.HairColor);
        }

        private void Select(int index)
        {
            _selected = index;
            for (int i = 0; i < _cellFrames.Length; i++) _cellFrames[i].enabled = i == index;
            Color32 color = HairPalette.ColorOf((byte)index);
            _previewFill.color = color;
            _previewLabel.text = "#" + HairPalette.ToHex(color);
        }

        private void Save()
        {
            if (_selected >= 0) _writer.Value.SetHairColor((byte)_selected);
            RequestClose();
        }
    }
}
