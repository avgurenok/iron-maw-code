using System;
using UnityEngine;

namespace Avgurenok.UI
{
    [RequireComponent(typeof(RectTransform))]
    public class RectTransformWatcher : MonoBehaviour
    {
        /// <summary>
        ///(OldSize, NewSize)
        /// </summary>
        public event Action<Vector2, Vector2> OnSizeChanged;

        private Rect _lastRect;

        private void Awake()
        {
            _lastRect = ((RectTransform)transform).rect;
        }

        // Unity callback, fired when the RectTransform's size changes
        private void OnRectTransformDimensionsChange()
        {
            var rt = (RectTransform)transform;
            var rect = rt.rect;
            var oldSize = _lastRect.size;
            var newSize = rect.size;
            if (oldSize != newSize)
            {
                _lastRect = rect;
                OnSizeChanged?.Invoke(oldSize, newSize);
            }
        }
    }
}