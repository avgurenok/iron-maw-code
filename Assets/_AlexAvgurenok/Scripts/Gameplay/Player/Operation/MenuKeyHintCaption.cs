using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Top-left yellow key block ("TAB   MENU", a gap, "WHEEL / Z / X   ITEMS"), held for 80 s from the local
    /// contributor's spawn. Players are recreated for every run (scene load or in-place restart) and never respawn
    /// mid-run, so it shows once per run. Built by PlayerInteractor.
    /// </summary>
    public class MenuKeyHintCaption : ContributorNotice
    {
        public const float HoldSeconds = 80f;
        private const string MenuLine = "TAB   MENU";
        private const string ItemsLine = "WHEEL / Z / X   ITEMS";

        /// <summary>Lowest canvas px (from the top) the block reaches; centered top lines must start below it.</summary>
        public const float BottomEdge = 6f + 3 * 18f + 4f;

        private static readonly Vector2 Margin = new(6f, 6f);

        protected override Vector2 ScreenAnchor => new(0f, 1f);
        protected override Vector2 EdgeMargin => Margin;

        private void Start()
        {
            // Lines are drawn centered: pad to one width so the block reads left-aligned.
            string menu = TranslateLines(MenuLine), items = TranslateLines(ItemsLine);
            int width = Mathf.Max(menu.Length, items.Length);
            ShowAlarm(menu.PadRight(width) + "\n\n" + items.PadRight(width), PrinterHintCaption.Ink, HoldSeconds);
        }
    }
}
