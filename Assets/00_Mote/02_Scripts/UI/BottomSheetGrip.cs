using UnityEngine;
using UnityEngine.EventSystems;

namespace DoHwa.UI
{
    public sealed class BottomSheetGrip : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IBeginDragHandler, IDragHandler, IEndDragHandler
    {
        [SerializeField] private RectTransform motionLayer;
        [SerializeField] private RectTransform grip;
        [SerializeField] private Animator panelAnimator;
        [SerializeField] private UnityEngine.UI.Image fullBackground;
        [SerializeField] private UnityEngine.UI.Button collapseButton;
        private RectTransform canvasRect;

        private static readonly int Held = Animator.StringToHash("Held");
        private RectTransform Panel => (RectTransform)transform;
        private RectTransform space;
        private Vector2 rest, start, offset, velocity;
        private int? pointer;
        private bool dragging, resizing, expanded;
        private float progress, startProgress, progressVelocity, travel;

        private void Awake()
        {
            space = (RectTransform)motionLayer.parent;
            canvasRect = (RectTransform)GetComponentInParent<Canvas>().rootCanvas.transform;
            collapseButton.onClick.AddListener(Collapse);
            rest = motionLayer.anchoredPosition;
        }

        private void Collapse()
        {
            expanded = false;
            progressVelocity = 0;
        }

        private float compactTarget, compactVelocity;
        public void SetCompactHeight(float height, bool animate = false)
        {
            compactTarget = height;
            if (animate && isActiveAndEnabled) return;
            compactVelocity = 0;
            Panel.sizeDelta = new Vector2(Panel.sizeDelta.x,height);
        }

        internal bool TakesScroll(PointerEventData e, bool atTop)
        {
            var delta = e.position - e.pressPosition;
            return Mathf.Abs(delta.y) > Mathf.Abs(delta.x) &&
                (expanded ? delta.y < 0 && atTop : delta.y > 0);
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
            dragging = true;
            startProgress = progress;
            progressVelocity = travel = 0;
            var delta = e.position - e.pressPosition;
            resizing = Mathf.Abs(delta.y) > Mathf.Abs(delta.x) && (expanded ? delta.y < 0 : delta.y > 0);
            e.eligibleForClick = false;
        }

        public void OnDrag(PointerEventData e)
        {
            if (!dragging || pointer != e.pointerId || !LocalPoint(e.position,e,out var position)) return;
            var pull = position-start;
            if (resizing)
            {
                travel = pull.y;
                progress = Mathf.Clamp01(startProgress + travel / Mathf.Max(1,AvailableHeight()-Panel.sizeDelta.y));
                ApplySize();
            }
            else if(e.pointerPressRaycast.gameObject == grip.gameObject)
                Move(pull.normalized * (48f * Mathf.Log(1f + .7f * pull.magnitude / 48f)));
        }

        public void OnEndDrag(PointerEventData e) { if (pointer == e.pointerId) Release(true); }
        public void OnPointerUp(PointerEventData e) { if (!dragging && pointer == e.pointerId) Release(true); }

        private void Release(bool commit)
        {
            if (commit && resizing && Mathf.Abs(travel) >= 68f) expanded = travel > 0;
            pointer = null;
            dragging = resizing = false;
            panelAnimator.SetBool(Held,false);
        }

        private bool LocalPoint(Vector2 point, PointerEventData e, out Vector2 local) =>
            RectTransformUtility.ScreenPointToLocalPointInRectangle(space,point,e.pressEventCamera,out local);

        private float AvailableHeight()
        {
            var safe = Screen.safeArea;
            return Mathf.Min(space.rect.height,space.rect.height * safe.height / Mathf.Max(1,Screen.height-safe.yMin));
        }

        private void ApplySize()
        {
            var panel = Panel;
            var bounds = space.rect;
            if (bounds.width <= 0 || bounds.height <= 0) return;
            float side = (1f-panel.sizeDelta.x/bounds.width)*.5f*progress;
            float bottom = -panel.anchoredPosition.y*progress/bounds.height;
            float top = bottom + (AvailableHeight()-panel.sizeDelta.y)*progress/bounds.height;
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
            bool showCollapse = expanded && progress > .96f;
            if (collapseButton.gameObject.activeSelf != showCollapse) collapseButton.gameObject.SetActive(showCollapse);
        }

        private void LateUpdate()
        {
            if (compactTarget > 0 && Panel.sizeDelta.y != compactTarget)
            {
                float height = Mathf.SmoothDamp(Panel.sizeDelta.y,compactTarget,ref compactVelocity,.09f,Mathf.Infinity,Time.unscaledDeltaTime);
                if (Mathf.Abs(height-compactTarget)<.1f) height=compactTarget;
                Panel.sizeDelta = new Vector2(Panel.sizeDelta.x,height);
            }
            float target = expanded ? 1 : 0;
            if (!resizing && progress != target)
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
            pointer=null;
            dragging=resizing=expanded=false;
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
