using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace DoHwa.UI
{
    public sealed class BottomSheetScrollRect : ScrollRect
    {
        private BottomSheetGrip sheet;
        private int? sheetPointer;

        [SerializeField] private RectMask2D horizontalEdgeMask;

        protected override void OnEnable()
        {
            base.OnEnable();
            if (horizontalEdgeMask) onValueChanged.AddListener(UpdateEdgeFade);
        }

        public override void Rebuild(CanvasUpdate phase)
        {
            base.Rebuild(phase);
            if (horizontalEdgeMask && phase == CanvasUpdate.PostLayout)
                UpdateEdgeFade(normalizedPosition);
        }

        private void UpdateEdgeFade(Vector2 position)
        {
            float overflow = Mathf.Max(0f, content.rect.width - viewport.rect.width);
            float left = Mathf.Clamp01(position.x) * overflow;
            float right = overflow - left;
            // Move the soft clipping boundary outside the rail as that end comes into view.
            float inset(float hidden) => Mathf.SmoothStep(-horizontalEdgeMask.softness.x, 32f, hidden / 80f);
            var padding = new Vector4(inset(left), 0f, inset(right), 0f);
            if (horizontalEdgeMask.padding != padding) horizontalEdgeMask.padding = padding;
        }

        protected override void Awake()
        {
            base.Awake();
            sheet = GetComponentInParent<BottomSheetGrip>();
        }

        public override void OnInitializePotentialDrag(PointerEventData e)
        {
            base.OnInitializePotentialDrag(e);
            if (sheet) sheet.OnInitializePotentialDrag(e);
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
            if (horizontalEdgeMask) onValueChanged.RemoveListener(UpdateEdgeFade);
            base.OnDisable();
        }
    }
}
