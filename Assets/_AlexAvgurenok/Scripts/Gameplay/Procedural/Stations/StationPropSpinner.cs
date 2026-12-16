using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>Slowly spins a decor part (giant fan rotor, clock hands) around local Z. Visual only.</summary>
    [DisallowMultipleComponent]
    public class StationPropSpinner : MonoBehaviour
    {
        [SerializeField] private float _degreesPerSecond = 24f;

        public float DegreesPerSecond
        {
            get => _degreesPerSecond;
            set => _degreesPerSecond = value;
        }

        private void Update() => transform.Rotate(0f, 0f, _degreesPerSecond * Time.deltaTime, Space.Self);
    }
}
