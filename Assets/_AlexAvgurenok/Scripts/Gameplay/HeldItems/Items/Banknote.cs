using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// $100 note printed by a Carrier safe (SafeMount) at each Repository. The altar well pays its face value flat, no
    /// station rate (AltarIntake; user 2026-11-30: money, not loot). Burns as small trash (fuel fields on the prefab).
    /// </summary>
    public class Banknote : HeldItemBase
    {
        [SerializeField, Min(0), Tooltip("Paid by the altar well as is ($), the station rate does not apply.")]
        private int _faceValue = 100;

        public int FaceValue => _faceValue;

        /// <summary>Marked from afar like other valuables.</summary>
        protected override bool IsWorldMarkable => true;
    }
}
