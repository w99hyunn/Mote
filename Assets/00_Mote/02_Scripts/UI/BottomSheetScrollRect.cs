using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace DoHwa.UI
{
    public sealed class BottomSheetScrollRect : ScrollRect
    {
        private BottomSheetGrip sheet;
        private int? sheetPointer;

        protected override void Awake()
        {
            base.Awake();
            sheet = GetComponentInParent<BottomSheetGrip>();
        }

        public override void OnBeginDrag(PointerEventData e)
        {
            if (e.button != PointerEventData.InputButton.Left || sheetPointer.HasValue) return;
            bool scrollable = vertical && content && content.rect.height > (viewport ? viewport : (RectTransform)transform).rect.height + 1f;
            bool atTop = !scrollable || verticalNormalizedPosition >= .995f;
            bool atBottom = !scrollable || verticalNormalizedPosition <= .005f;
            if (sheet && sheet.TakesScroll(e, atTop, atBottom))
            {
                StopMovement();
                sheetPointer = e.pointerId;
                sheet.OnBeginDrag(e);
            }
            else base.OnBeginDrag(e);
        }

        public override void OnDrag(PointerEventData e)
        {
            if (sheetPointer == e.pointerId) sheet.OnDrag(e);
            else if (!sheetPointer.HasValue) base.OnDrag(e);
        }

        public override void OnEndDrag(PointerEventData e)
        {
            if (sheetPointer == e.pointerId)
            {
                sheet.OnEndDrag(e);
                sheetPointer = null;
            }
            else if (!sheetPointer.HasValue) base.OnEndDrag(e);
        }

        protected override void OnDisable()
        {
            sheetPointer = null;
            base.OnDisable();
        }
    }
}
