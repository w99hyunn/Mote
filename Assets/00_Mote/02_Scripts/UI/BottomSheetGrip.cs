using UnityEngine;
using UnityEngine.EventSystems;

namespace DoHwa.UI
{
    public sealed class BottomSheetGrip : MonoBehaviour, IInitializePotentialDragHandler, IPointerDownHandler, IPointerUpHandler, IBeginDragHandler, IDragHandler, IEndDragHandler
    {
        [SerializeField] private RectTransform motionLayer;
        [SerializeField] private RectTransform grip;
        [SerializeField] private Animator panelAnimator;
        [SerializeField] private UnityEngine.UI.Image fullBackground;
        [SerializeField] private UnityEngine.UI.Button collapseButton;
        [SerializeField] private CanvasGroup collapseGroup;
        [SerializeField] private UnityEngine.UI.Button closeButton;
        private RectTransform canvasRect;

        private static readonly int Held = Animator.StringToHash("Held");
        private RectTransform Panel => (RectTransform)transform;
        private RectTransform space;
        private Vector2 rest, start, offset, velocity;
        private enum DragAction { None, Elastic, Expand, Collapse, Dismiss, Ignore }

        private int? pointer, potentialPointer;
        private UiPanelReveal reveal;
        private bool pressedWhenCompact;
        private DragAction action;
        private bool expanded;
        private bool IsResizing => action == DragAction.Expand || action == DragAction.Collapse;
        private bool FullyCompact => reveal.IsFullyOpen && !expanded && !IsResizing && progress == 0f;
        private float progress, startProgress, progressVelocity, travel;

        private void Awake()
        {
            TryGetComponent<UiPanelReveal>(out var panelReveal);
            reveal = panelReveal;
            space = (RectTransform)motionLayer.parent;
            canvasRect = (RectTransform)GetComponentInParent<Canvas>().rootCanvas.transform;
            collapseButton.onClick.AddListener(Collapse);
            rest = motionLayer.anchoredPosition;
        }

        [SerializeField] private UnityEngine.Events.UnityEvent sizeChanged = new();

        private void Collapse()
        {
            expanded = false;
            sizeChanged.Invoke();
            progressVelocity = 0;
        }

        public void OnInitializePotentialDrag(PointerEventData e)
        {
            if (e.button == PointerEventData.InputButton.Left && (!pointer.HasValue || pointer == e.pointerId))
            {
                potentialPointer = e.pointerId;
                pressedWhenCompact = FullyCompact;
            }
        }

        private DragAction Classify(PointerEventData e)
        {
            if (potentialPointer != e.pointerId || !reveal.IsFullyOpen)
                return DragAction.Ignore;
            var delta = e.position - e.pressPosition;
            if (Mathf.Abs(delta.x) >= Mathf.Abs(delta.y)) return DragAction.Elastic;
            if (delta.y > 0) return expanded ? DragAction.Elastic : DragAction.Expand;
            if (expanded) return DragAction.Collapse;
            return pressedWhenCompact && FullyCompact ? DragAction.Dismiss : DragAction.Ignore;
        }

        internal bool TakesScroll(PointerEventData e, bool atTop, bool atBottom)
        {
            var candidate = Classify(e);
            return candidate == DragAction.Expand ? atBottom :
                atTop && (candidate == DragAction.Collapse || candidate == DragAction.Dismiss);
        }

        public void OnPointerDown(PointerEventData e)
        {
            if (pointer.HasValue || e.button != PointerEventData.InputButton.Left) return;
            pointer = e.pointerId;
            panelAnimator.SetBool(Held,true);
        }

        public void OnBeginDrag(PointerEventData e)
        {
            if (e.button != PointerEventData.InputButton.Left || pointer.HasValue && pointer != e.pointerId) return;
            OnPointerDown(e);
            if (!LocalPoint(e.pressPosition,e,out start)) return;
            action = Classify(e);
            startProgress = progress;
            travel = 0;
            if (IsResizing) progressVelocity = 0;
            if (action != DragAction.Elastic) panelAnimator.SetBool(Held, false);
            e.eligibleForClick = false;
        }

        public void OnDrag(PointerEventData e)
        {
            if (pointer != e.pointerId || !LocalPoint(e.position,e,out var position)) return;
            var pull = position-start;
            if (IsResizing)
            {
                travel = pull.y;
                progress = Mathf.Clamp01(startProgress + travel / Mathf.Max(1,AvailableHeight(Screen.safeArea.yMax)-Panel.sizeDelta.y));
                ApplySize();
            }
            else if(action == DragAction.Elastic && e.pointerPressRaycast.gameObject == grip.gameObject)
                Move(pull.normalized * (48f * Mathf.Log(1f + .7f * pull.magnitude / 48f)));
        }

        public void OnEndDrag(PointerEventData e)
        {
            if (action == DragAction.None || pointer != e.pointerId) return;
            if (action == DragAction.Dismiss && FullyCompact && closeButton && closeButton.IsInteractable() && LocalPoint(e.position, e, out var end))
            {
                Vector2 pull = end - start;
                float dismissDistance = Mathf.Clamp(Panel.sizeDelta.y * .38f, 120f, 220f);
                if (-pull.y >= dismissDistance && -pull.y > Mathf.Abs(pull.x))
                {
                    Release(false);
                    closeButton.onClick.Invoke();
                    return;
                }
            }
            Release(true);
        }
        public void OnPointerUp(PointerEventData e) { if (action == DragAction.None && pointer == e.pointerId) Release(true); }

        private void Release(bool commit)
        {
            if (commit && ((action == DragAction.Expand && travel >= 68f) || (action == DragAction.Collapse && travel <= -68f)))
            {
                expanded = action == DragAction.Expand;
                sizeChanged.Invoke();
            }
            pointer = potentialPointer = null;
            action = DragAction.None;
            panelAnimator.SetBool(Held,false);
        }

        private bool LocalPoint(Vector2 point, PointerEventData e, out Vector2 local) =>
            RectTransformUtility.ScreenPointToLocalPointInRectangle(space,point,e.pressEventCamera,out local);

        private float AvailableHeight(float safeTopY)
        {
            // The HUD uses a screen-space overlay canvas.
            RectTransformUtility.ScreenPointToLocalPointInRectangle(space, new Vector2(0, safeTopY), null, out var top);
            return Mathf.Clamp(top.y - space.rect.yMin, 0f, space.rect.height);
        }

        private void ApplySize()
        {
            var panel = Panel;
            var bounds = space.rect;
            if (bounds.width <= 0 || bounds.height <= 0) return;
            float side = (1f-panel.sizeDelta.x/bounds.width)*.5f*progress;
            float bottom = -panel.anchoredPosition.y*progress/bounds.height;
            float top = bottom + (AvailableHeight(Screen.safeArea.yMax)-panel.sizeDelta.y)*progress/bounds.height;
            panel.anchorMin = new Vector2(.5f-side,bottom);
            panel.anchorMax = new Vector2(.5f+side,top);
            float blend = Mathf.SmoothStep(0,1,Mathf.InverseLerp(.78f,1f,progress));
            bool show = blend > 0;
            if (fullBackground.gameObject.activeSelf != show) fullBackground.gameObject.SetActive(show);
            if (show)
            {
                var canvasBounds = canvasRect.rect;
                Vector2 min = panel.InverseTransformPoint(canvasRect.TransformPoint(canvasBounds.min));
                Vector2 max = panel.InverseTransformPoint(canvasRect.TransformPoint(canvasBounds.max));
                fullBackground.rectTransform.offsetMin = Vector2.Min(Vector2.zero,min-panel.rect.min)*blend;
                fullBackground.rectTransform.offsetMax = Vector2.Max(Vector2.zero,max-panel.rect.max)*blend;
                fullBackground.color = new Color(1,1,1,blend);
            }
            float visibility = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.45f, 1f, progress));
            collapseGroup.alpha = visibility;
            bool canCollapse = expanded && visibility >= .95f;
            collapseGroup.interactable = canCollapse;
            collapseGroup.blocksRaycasts = canCollapse;
        }

        private void LateUpdate()
        {
            float target = expanded ? 1 : 0;
            if (!IsResizing && progress != target)
            {
                progress = Mathf.SmoothDamp(progress,target,ref progressVelocity,.12f,Mathf.Infinity,Time.unscaledDeltaTime);
                if (Mathf.Abs(progress-target)<.0005f) progress=target;
                ApplySize();
            }
            else if (progress>0) ApplySize();
            if (pointer.HasValue || offset==Vector2.zero) return;
            var next=Vector2.SmoothDamp(offset,Vector2.zero,ref velocity,.105f,Mathf.Infinity,Time.unscaledDeltaTime);
            Move(next.sqrMagnitude<.0064f ? Vector2.zero : next);
        }

        private void Move(Vector2 value)
        {
            offset=value;
            motionLayer.anchoredPosition=rest+value;
        }

        private void OnDisable()
        {
            pointer=potentialPointer=null;
            action = DragAction.None;
            expanded = false;
            progress=progressVelocity=0;
            velocity=Vector2.zero;
            if (space) { ApplySize(); Move(Vector2.zero); }
        }

        private void OnApplicationFocus(bool focused)
        {
            if (!focused && pointer.HasValue) Release(false);
        }
    }
}
