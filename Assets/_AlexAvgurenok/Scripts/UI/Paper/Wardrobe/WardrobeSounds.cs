using Avgurenok.API;
using Avgurenok.Gameplay;
using UnityEngine;

namespace Avgurenok.UI
{
    public enum WardrobeSound { Open, Close, Brush, Select, Buy, Denied, Stamp, Wear, CountTick, Credit, Sparkle }

    /// <summary>
    /// Every wardrobe UI sound goes through here: its own UI slot in AudioTuning → Wardrobe, or, while that slot is
    /// empty, the placeholder named in the slot's tooltip (a menu sound or a UI twin of the station shop cue).
    /// UISoundType only: the main menu never plays an SFXType (game SFX download later, GameSfxGate).
    /// </summary>
    public static class WardrobeSounds
    {
        public static void Play(WardrobeSound sound)
        {
            AudioTuningSO tuning = AudioTuningSO.Instance;
            if (tuning == null) return;
            AudioTuningSO.WardrobeSection w = tuning.Wardrobe;
            UiCue cue = sound switch
            {
                WardrobeSound.Open => w.open,
                WardrobeSound.Close => w.close,
                WardrobeSound.Brush => w.brush,
                WardrobeSound.Select => w.select,
                WardrobeSound.Buy => w.buy,
                WardrobeSound.Denied => w.denied,
                WardrobeSound.Stamp => w.stamp,
                WardrobeSound.Wear => w.wear,
                WardrobeSound.CountTick => w.countTick,
                WardrobeSound.Credit => w.credit,
                _ => w.sparkle,
            };
            if (cue.IsSet)
            {
                float jitter = sound switch
                {
                    WardrobeSound.Brush => w.brushPitchJitter,
                    WardrobeSound.Select => w.selectPitchJitter,
                    WardrobeSound.Wear => w.wearPitchJitter,
                    _ => 0f,
                };
                Play2D(cue, 1f + Random.Range(-jitter, jitter));
                return;
            }

            switch (sound)
            {
                case WardrobeSound.Open: Menu(MenuSoundEvent.Click); break;
                case WardrobeSound.Close: Menu(MenuSoundEvent.CardCollapse); break;
                case WardrobeSound.Brush: Menu(MenuSoundEvent.Hover); break;
                case WardrobeSound.Select: Menu(MenuSoundEvent.CardRaise); break;
                case WardrobeSound.Wear: Menu(MenuSoundEvent.Click); break;
                case WardrobeSound.Buy: Play2D(new UiCue(UISoundType.CashRegisterPurchase0, 1f)); break;
                case WardrobeSound.Denied: Play2D(new UiCue(UISoundType.PurchaseRefusal0, 1f)); break;
            }
        }

        private static void Play2D(UiCue cue, float pitch = 1f)
        {
            if (!cue.IsSet || !ServiceLocator.TryResolve(out IAudioWriteService audio)) return;
            audio.PlayUISound(cue.ui, cue.volume, pitch);
        }

        private static void Menu(MenuSoundEvent e)
        {
            if (ServiceLocator.TryResolve(out IMenuSoundService sounds)) sounds.Play(e);
        }
    }
}
