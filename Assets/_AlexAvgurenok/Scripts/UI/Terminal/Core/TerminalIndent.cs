using Avgurenok.API;
using TMPro;
using UnityEngine;

namespace Avgurenok.UI
{

    /// <summary>
    /// FIXING INDENT IF CONSOLE IS EMPTY
    /// </summary>
    [RequireComponent(typeof(TMP_Text))]
    public class TerminalIndent : MonoBehaviour
    {
        [SerializeField, RequiredValue] private GameObject _historyContainer;
        private TMP_Text TMPText => OtherUtils.GetOrFind(ref _lazyText, this);
        private TMP_Text _lazyText;

        private void Awake() => ChangeNameIfNeeded();
        private void Update() => ChangeNameIfNeeded();

        private void ChangeNameIfNeeded()
        {
            bool textAbove = _historyContainer.transform.childCount > 0;
            if (textAbove && TMPText.text != Text.Indent.ToString())
                TMPText.text = Text.Indent.ToString();
            else if (!textAbove) // DON`T INDENT IF NO ONE ABOVE
                TMPText.text = " ";
        }
    }
}