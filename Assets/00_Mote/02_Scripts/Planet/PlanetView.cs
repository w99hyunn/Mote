using System;
using DoHwa.UI;
using UnityEngine;
using UnityEngine.EventSystems;

namespace DoHwa.Planet
{
    public sealed class PlanetView : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IBeginDragHandler, IDragHandler, IPointerClickHandler, IScrollHandler
    {
        [SerializeField] private Camera viewCamera;
        [SerializeField] private MeshCollider terrain;
        [SerializeField] private Renderer groundSurface;
        private static readonly int WaterLayout = Shader.PropertyToID("_WaterLayout");
        private MaterialPropertyBlock waterProperties;

        public void ApplyTerrain(PlanetDecorationCatalog.TerrainPreset preset)
        {
            waterProperties ??= new MaterialPropertyBlock();
            SetWaterLayout(groundSurface, preset.waterLayout);
        }

        private void SetWaterLayout(Renderer surface, int layout)
        {
            surface.GetPropertyBlock(waterProperties);
            waterProperties.SetFloat(WaterLayout, layout);
            surface.SetPropertyBlock(waterProperties);
        }

        public void PlaceOnSurface(Transform model, Vector3 direction, float yaw)
        {
            direction.Normalize();
            Vector3 outside = transform.TransformPoint(direction * 1.2f);
            var ray = new Ray(outside, transform.position - outside);
            Vector3 normal = direction;
            Vector3 position = direction;
            if (terrain.Raycast(ray, out var hit, Vector3.Distance(outside, transform.position)))
            {
                position = transform.InverseTransformPoint(hit.point);
                normal = transform.InverseTransformDirection(hit.normal).normalized;
            }
            var heading = Quaternion.FromToRotation(Vector3.up, direction) * Quaternion.AngleAxis(yaw, Vector3.up);
            model.SetLocalPositionAndRotation(position, Quaternion.FromToRotation(direction, normal) * heading);
        }
        public event Action<Vector3> SurfaceTapped;
        public event Func<Vector3, bool, bool> TryGrab;
        public event Action<Vector3> MoveGrab;
        public event Action<bool> EndGrab;

        private Vector2 velocity;
        private int? pointer, secondPointer;
        private Vector2 firstPosition, secondPosition;
        private bool grabbing, usedPinch, navigating;
        private const float FocusDragFraction = .05f;
        private const float FocusReleaseDelay = .12f;
        private Vector2 dragOrigin;
        private float focusUntil;
        public bool IsNavigating => navigating;
        private Vector3 pressDirection;
        private float holdAt = float.PositiveInfinity;
        private float lastDrag, zoom, targetZoom;
        internal float? TravelProgress { get; private set; }

        internal void BeginTravel()
        {
            ResetGesture();
            targetZoom = zoom;
            TravelProgress = 0f;
        }

        internal void SetTravelProgress(float? progress) => TravelProgress = progress;

        private float overviewRatio = .5f;
        [SerializeField, Range(1f, 2f)] private float maximumDetailScale = 1.3f;
        private Vector3 origin;

        private void Awake() => origin = transform.localPosition;

        public void Face(Vector3 direction)
        {
            if (direction.sqrMagnitude < Mathf.Epsilon) return;
            Vector3 facing = transform.TransformDirection(direction.normalized);
            transform.rotation = Quaternion.FromToRotation(facing, -viewCamera.transform.forward) * transform.rotation;
            velocity = Vector2.zero;
        }

        private void Turn(Vector2 delta)
        {
            Vector3 axis = viewCamera.transform.right * delta.x + viewCamera.transform.up * delta.y;
            float degrees = axis.magnitude;
            if (degrees > 0f)
                transform.rotation = Quaternion.AngleAxis(degrees, axis / degrees) * transform.rotation;
        }

        internal void Twist(Vector2 previousAxis, Vector2 axis, Camera camera)
        {
            // Ignore rotation when the touch points pass too close to each other.
            Vector2 delta = axis - previousAxis;
            Vector2 nearest = Vector2.Lerp(previousAxis, axis,
                -Vector2.Dot(previousAxis, delta) / Mathf.Max(delta.sqrMagnitude, Mathf.Epsilon));
            if (nearest.sqrMagnitude > 4f)
                transform.Rotate(camera.transform.forward, Vector2.SignedAngle(previousAxis, axis), Space.World);
        }

        private void LateUpdate()
        {
            float dt = Time.unscaledDeltaTime;
            if (Time.unscaledTime >= holdAt)
            {
                holdAt = float.PositiveInfinity;
                if (!SystemUI.PopupCapturesInput)
                    grabbing = TryGrab?.Invoke(pressDirection, true) == true;
            }
            if (SystemUI.PopupCapturesInput) velocity = Vector2.zero;
            if (!pointer.HasValue && velocity.sqrMagnitude > .01f)
            {
                float decay = Mathf.Exp(-6f * dt);
                Turn(velocity * ((1f - decay) / 6f));
                velocity *= decay;
            }
            if (navigating && !pointer.HasValue && Time.unscaledTime >= focusUntil)
                navigating = false;
            zoom = Mathf.Lerp(zoom, targetZoom, 1f - Mathf.Exp(-8f * dt));
            float distance = Vector3.Dot(transform.position - viewCamera.transform.position, viewCamera.transform.forward);
            float halfHeight = viewCamera.orthographic ? viewCamera.orthographicSize :
                distance * Mathf.Tan(viewCamera.fieldOfView * Mathf.Deg2Rad * .5f);
            float width = halfHeight * viewCamera.aspect;
            float detailRadius = Mathf.Min(halfHeight * .88f, width * 1.63f);
            overviewRatio = Mathf.Min(halfHeight * .56f, width * .81f) / detailRadius;
            float visibleZoom = Mathf.Lerp(zoom, 1f, TravelProgress.GetValueOrDefault());
            float radius = detailRadius * Mathf.Pow(overviewRatio, visibleZoom);
            transform.localScale = Vector3.one * radius;
            transform.localPosition = origin + Vector3.down * (1f - Mathf.Clamp01(visibleZoom)) * halfHeight * .23f;
        }

        private bool TrySurface(PointerEventData e, out Vector3 direction)
        {
            var hit = e.pointerCurrentRaycast;
            direction = transform.InverseTransformPoint(hit.worldPosition).normalized;
            return hit.gameObject == gameObject && !SystemUI.PopupCapturesInput;
        }

        public void OnPointerDown(PointerEventData e)
        {
            if (TravelProgress.HasValue || e.button != PointerEventData.InputButton.Left || SystemUI.PopupCapturesInput) return;
            if (pointer.HasValue)
            {
                if (pointer == e.pointerId || secondPointer.HasValue) return;
                holdAt = float.PositiveInfinity;
                secondPointer = e.pointerId;
                secondPosition = e.position;
                navigating = false;
                usedPinch = true;
                if (grabbing) EndGrab?.Invoke(false);
                grabbing = false;
            }
            else
            {
                pointer = e.pointerId;
                firstPosition = dragOrigin = e.position;
                usedPinch = false;
                if (TrySurface(e, out pressDirection)) holdAt = Time.unscaledTime + .45f;
            }
            velocity = Vector2.zero;
        }

        public void OnBeginDrag(PointerEventData e)
        {
            if (pointer != e.pointerId || usedPinch) return;
            e.eligibleForClick = false;
            holdAt = float.PositiveInfinity;
            if (grabbing) return;
            var start = e.pointerPressRaycast;
            grabbing = start.gameObject == gameObject && TryGrab?.Invoke(transform.InverseTransformPoint(start.worldPosition).normalized, false) == true;
        }

        public void OnDrag(PointerEventData e)
        {
            if (SystemUI.PopupCapturesInput || (pointer != e.pointerId && secondPointer != e.pointerId)) return;
            Vector2 previousAxis = secondPosition - firstPosition;
            if (pointer == e.pointerId) firstPosition = e.position;
            else secondPosition = e.position;
            if (secondPointer.HasValue)
            {
                Vector2 axis = secondPosition - firstPosition;
                float span = axis.magnitude;
                float previousSpan = previousAxis.magnitude;
                if (previousSpan > 1f && span > 1f)
                {
                    if (!Mathf.Approximately(span, previousSpan)) ScaleBy(span / previousSpan);
                    Twist(previousAxis, axis, viewCamera);
                }
                return;
            }
            if (grabbing)
            {
                if (TrySurface(e, out var direction)) MoveGrab?.Invoke(direction);
                return;
            }
            float focusDistance = Mathf.Min(Screen.width, Screen.height) * FocusDragFraction;
            if ((firstPosition - dragOrigin).sqrMagnitude >= focusDistance * focusDistance) navigating = true;
            float step = Mathf.Lerp(88f, 160f, zoom) / Mathf.Max(1, Mathf.Min(Screen.width, Screen.height));
            var delta = new Vector2(e.delta.y, -e.delta.x) * step;
            Turn(delta);
            lastDrag = Time.unscaledTime;
            velocity = Vector2.ClampMagnitude(delta / Mathf.Max(.008f, Time.unscaledDeltaTime), 160f);
        }

        public void OnPointerUp(PointerEventData e)
        {
            if (pointer != e.pointerId && secondPointer != e.pointerId) return;
            holdAt = float.PositiveInfinity;
            if (usedPinch || grabbing) e.eligibleForClick = false;
            if (secondPointer.HasValue)
            {
                if (pointer == e.pointerId)
                {
                    pointer = secondPointer;
                    firstPosition = secondPosition;
                }
                secondPointer = null;
                dragOrigin = firstPosition;
                return;
            }
            if (grabbing)
            {
                bool onSurface = TrySurface(e, out var direction);
                bool moved = onSurface && e.dragging;
                if (moved) MoveGrab?.Invoke(direction);
                EndGrab?.Invoke(moved);
            }
            if (Time.unscaledTime - lastDrag > .08f) velocity = Vector2.zero;
            grabbing = false;
            if (navigating) focusUntil = Time.unscaledTime + FocusReleaseDelay;
            pointer = null;
        }

        public void OnPointerClick(PointerEventData e)
        {
            if (TravelProgress.HasValue || e.button != PointerEventData.InputButton.Left || !e.eligibleForClick || e.dragging || !TrySurface(e, out var direction)) return;
            SurfaceTapped?.Invoke(direction);
        }

        private void ScaleBy(float factor)
        {
            float logRatio = Mathf.Log(overviewRatio);
            targetZoom = Mathf.Clamp(targetZoom + Mathf.Log(factor) / logRatio,
                Mathf.Log(maximumDetailScale) / logRatio, 1f);
        }

        public void OnScroll(PointerEventData e)
        {
            if (TravelProgress.HasValue || pointer.HasValue || SystemUI.PopupCapturesInput || Mathf.Approximately(e.scrollDelta.y, 0f)) return;
            ScaleBy(Mathf.Exp(Mathf.Clamp(e.scrollDelta.y, -12f, 12f) * .025f));
        }

        public void ToggleDistance()
        {
            if (!TravelProgress.HasValue) targetZoom = targetZoom < .5f ? 1f : 0f;
        }

        private void OnDisable() => ResetGesture();

        private void ResetGesture()
        {
            holdAt = float.PositiveInfinity;
            if (grabbing) EndGrab?.Invoke(false);
            secondPointer = null;
            navigating = false;
            pointer = null;
            grabbing = false;
            velocity = Vector2.zero;
        }
    }
}
