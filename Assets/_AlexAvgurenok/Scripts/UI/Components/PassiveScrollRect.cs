using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Avgurenok.UI
{
    public class PassiveScrollRect : ScrollRect
    {
        public bool ignorePointerInput = true;

        public override void OnBeginDrag(PointerEventData eventData)
        {
            if (ignorePointerInput) return;
            base.OnBeginDrag(eventData);
        }

        public override void OnDrag(PointerEventData eventData)
        {
            if (ignorePointerInput) return;
            base.OnDrag(eventData);
        }

        public override void OnEndDrag(PointerEventData eventData)
        {
            if (ignorePointerInput) return;
            base.OnEndDrag(eventData);
        }

        public override void OnScroll(PointerEventData data)
        {
            if (ignorePointerInput) return;
            base.OnScroll(data);
        }
    }
}