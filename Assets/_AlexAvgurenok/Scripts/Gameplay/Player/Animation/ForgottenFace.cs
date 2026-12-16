using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Atlas face: the face mesh is mapped to cell 0 of a Columns×Rows grid and the frame is picked by offsetting
    /// _BaseMap_ST via MaterialPropertyBlock (the material is shared by all players). Cells go left to right,
    /// top to bottom, 0 is top-left. Blinking runs on the retro clock like the rest of the body.
    /// </summary>
    public class ForgottenFace : MonoBehaviour
    {
        [SerializeField, RequiredValue] private Renderer _faceRenderer;
        [SerializeField, Min(1)] private int _columns = 4;
        [SerializeField, Min(1)] private int _rows = 4;

        [Header("Frames")]
        [SerializeField] private int _eyesOpenFrame = 0;
        [SerializeField] private int _eyesClosedFrame = 1;

        [Header("Blink")]
        [Tooltip("Pause between blinks in seconds (random within range).")]
        [SerializeField] private Vector2 _blinkInterval = new(2.5f, 6f);
        [Tooltip("How many retro ticks the eyes stay closed. 1 tick at 12 FPS ≈ 83 ms.")]
        [SerializeField, Min(1)] private int _blinkTicks = 2;

        private static readonly int BaseMapStId = Shader.PropertyToID("_BaseMap_ST");

        private MaterialPropertyBlock _block;
        private int _baseFrame;
        private int _shownFrame = -1;
        private float _nextBlinkTime;
        private int _closedTicksLeft;

        /// <summary>Base facial expression (emotion). Blinking is layered on top while the eyes are "open".</summary>
        public void SetBaseFrame(int frame) => _baseFrame = frame;

        private void Awake()
        {
            _block = new MaterialPropertyBlock();
            _baseFrame = _eyesOpenFrame;
            ScheduleBlink();
        }

        private void LateUpdate()
        {
            if (!RetroAnimationClock.Ticked) return;

            if (_closedTicksLeft > 0)
            {
                _closedTicksLeft--;
                Show(_eyesClosedFrame);
                return;
            }

            if (Time.time >= _nextBlinkTime)
            {
                _closedTicksLeft = _blinkTicks - 1;
                ScheduleBlink();
                Show(_eyesClosedFrame);
                return;
            }

            Show(_baseFrame);
        }

        private void ScheduleBlink() => _nextBlinkTime = Time.time + Random.Range(_blinkInterval.x, _blinkInterval.y);

        private void Show(int frame)
        {
            if (frame == _shownFrame) return;
            _shownFrame = frame;

            int column = frame % _columns;
            int row = frame / _columns;

            // Per-material block (index 0): frost tint / corpse write index 0 too, and an index block hides the renderer-wide one.
            // Tiling 1:1: mesh UVs already fit cell 0, so offset by whole cells. V grows up, rows go down.
            _faceRenderer.GetPropertyBlock(_block, 0);
            _block.SetVector(BaseMapStId, new Vector4(1f, 1f, column / (float)_columns, -row / (float)_rows));
            _faceRenderer.SetPropertyBlock(_block, 0);
        }
    }
}
