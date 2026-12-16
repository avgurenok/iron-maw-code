using TMPro;

namespace Avgurenok.API
{
    public interface ITerminalUIFeedbacker
    {
        string PromptText { get; set; }

        TMP_Text InstantiateBlankLine(string name = null);

        TMP_Text InstantiateInvisible(string name = null);

        void EnableInput();

        void DisableInput();

        void HideInput();

        void ShowInput();
    }
}