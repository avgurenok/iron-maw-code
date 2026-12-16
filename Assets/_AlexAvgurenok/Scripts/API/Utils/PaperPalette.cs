using UnityEngine;

namespace Avgurenok.API
{
    /// <summary>
    /// One paper and one ink for every printed thing: menu sheets, the cab fax, the manual.
    /// Warm antique white, never pure white — pure white on a dark screen reads as a glowing panel, not paper.
    /// </summary>
    public static class PaperPalette
    {
        public static readonly Color32 Paper = new(232, 224, 205, 255);
        /// <summary>Index cards and slips: a shade darker, so a card on a sheet still reads as a separate piece.</summary>
        public static readonly Color32 Card = new(221, 211, 187, 255);
        /// <summary>Cool pale-blue slip for the language card, so it reads apart from the warm sheets.</summary>
        public static readonly Color32 BlueSlip = new(190, 208, 216, 255);
        public static readonly Color32 Ink = new(38, 34, 36, 255);
        /// <summary>Secondary print: form labels, footers, hints. Alpha 150 was unreadable under the retro ink cells.</summary>
        public static readonly Color32 FadedInk = new(38, 34, 36, 200);
        /// <summary>Rubber stamp red for warnings and the one thing on a sheet that must be noticed.</summary>
        public static readonly Color32 Stamp = new(150, 42, 36, 255);
        /// <summary>Bright green ink for the one public number on a sheet: the contributor's MAX (longest distance).</summary>
        public static readonly Color32 GreenInk = new(10, 112, 42, 255);
        /// <summary>Fluorescent highlighter pen over a hovered control: the one loud color a real desk has.</summary>
        public static readonly Color32 Marker = new(255, 214, 0, 150);
        public static readonly Color32 MarkerPressed = new(255, 168, 0, 200);

        // ── Menu desk: three materials, one per job (2026-12-02) ──
        /// <summary>The main sheet: the brightest paper on the desk, so the eye lands on it first.</summary>
        public static readonly Color32 BrightPaper = new(244, 238, 222, 255);
        /// <summary>Signal orange: primary actions and the current choice, nothing else.</summary>
        public static readonly Color32 Signal = new(228, 86, 24, 255);
        public static readonly Color32 SignalHover = new(250, 118, 40, 255);
        public static readonly Color32 SignalPressed = new(186, 60, 16, 255);
        /// <summary>Manila folder stock for the worker profile: personal file, warmer and darker than the main sheet.</summary>
        public static readonly Color32 Kraft = new(206, 172, 112, 255);
        /// <summary>The profile folder's tab and photo mount: a shade darker than its stock.</summary>
        public static readonly Color32 KraftDark = new(170, 134, 80, 255);
        /// <summary>Cool card for technical helpers (full screen, language): reads apart from the game's warm paper.</summary>
        public static readonly Color32 Tag = new(150, 182, 200, 255);
        /// <summary>Translucent masking tape holding pieces to the desk.</summary>
        public static readonly Color32 Tape = new(236, 222, 168, 190);
        /// <summary>Faint ledger band behind every other statistics row.</summary>
        public static readonly Color32 LedgerBand = new(255, 246, 226, 70);
        public static readonly Color32 Shadow = new(0, 0, 0, 120);
        public static readonly Color32 Backdrop = new(8, 7, 7, 255);
        /// <summary>Behind a dialog slip: whatever sheet is under it is still guessable, but out of the way.</summary>
        public static readonly Color32 Dim = new(8, 7, 7, 236);
    }
}
