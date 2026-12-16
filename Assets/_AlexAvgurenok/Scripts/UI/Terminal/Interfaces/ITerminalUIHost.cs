namespace Avgurenok.API
{
    public interface ITerminalUIHost
    {
        void OpenPanel(UIPanel panel);
        void Back();
        void HandleOverlayInstruction(OverlayInstruction overlay);
        void HideOpenedPanel(UIPanel panel);
        void ShowOpenedPanel(UIPanel panel);
    }
}