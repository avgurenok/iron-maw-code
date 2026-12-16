using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Translation tables per language (TSV, see <see cref="LocTable"/>). English needs none: its text is the key.
    /// Asset: Settings/LocalizationSettings (Preloaded Assets of Player Settings and every Web Build Profile).
    /// </summary>
    [CreateAssetMenu(fileName = "LocalizationSettings", menuName = "IRON MAW/Localization Settings")]
    public class LocalizationSettingsSO : PreloadedSettings<LocalizationSettingsSO>
    {
        [Tooltip("Localization/ru.txt: english \\t russian \\t max \\t note.")]
        [SerializeField] private TextAsset _russian;

        public TextAsset TableFor(GameLanguage language) => language switch
        {
            GameLanguage.Russian => _russian,
            _ => null,
        };
    }
}
