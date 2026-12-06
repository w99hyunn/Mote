using System;
using System.Collections.Generic;
using Mote.UI;
using UnityEngine;
using UnityEngine.EventSystems;

namespace Mote.Planet
{
    public sealed class PlanetView : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IBeginDragHandler, IDragHandler, IPointerClickHandler, IScrollHandler
    {
        [SerializeField] private Camera viewCamera;
        [SerializeField] private MeshCollider terrain;
        [SerializeField] private Renderer groundSurface;
        private static readonly int WaterLayout = Shader.PropertyToID("_WaterLayout");
        private static readonly int GrassScale = Shader.PropertyToID("_GrassScale");
        private static readonly int DeepWater = Shader.PropertyToID("_DeepWater");
        private static readonly int OpenWater = Shader.PropertyToID("_OpenWater");
        private static readonly int Shallows = Shader.PropertyToID("_Shallows");
        private static readonly int SnowCover = Shader.PropertyToID("_SnowCover");
        private MaterialPropertyBlock waterProperties;

        public void ApplyTerrain(PlanetDecorationCatalog.TerrainPreset preset, PlanetDecorationCatalog.GrassPalette palette)
        {
            waterProperties ??= new MaterialPropertyBlock();
            groundSurface.GetPropertyBlock(waterProperties);
            waterProperties.SetFloat(WaterLayout, preset.waterLayout);
            waterProperties.SetVector(GrassScale, palette.pigmentScale);
            waterProperties.SetVector(DeepWater, palette.deepWater);
            waterProperties.SetVector(OpenWater, palette.openWater);
            waterProperties.SetVector(Shallows, palette.shallows);
            waterProperties.SetFloat(SnowCover, palette.snowCovered ? 1f : 0f);
            groundSurface.SetPropertyBlock(waterProperties);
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
        internal event Action<Vector2> Turned;
        public event Action<Vector3> SurfaceTapped;
        public event Action<int> DecorationHeld;
        internal event Func<int, bool> TryTapDecoration;
        [SerializeField] private Transform placedDecorations;
        internal Transform FocusedDecoration { get; private set; }
        private Transform focusModel;
        private Renderer[] focusMeshes = Array.Empty<Renderer>();
        private Transform pressedDecoration;
        internal int PressedDecorationIndex => pressedDecoration && pressedDecoration.parent == placedDecorations ? pressedDecoration.GetSiblingIndex() : -1;
        private bool consumedHold;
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
        private const float OverviewZoom = 1f;
        internal float OverviewAmount => Mathf.Clamp01(zoom);
        internal bool OverviewRequested => targetZoom == OverviewZoom;
        internal bool AtOverview => OverviewRequested && zoom == OverviewZoom;
        internal void ZoomToOverview() => targetZoom = OverviewZoom;
        internal float? TravelProgress { get; private set; }

        // Camera-relative rotation (including two-finger roll), then zoom within the device's range.
        internal float[] CaptureViewpoint()
        {
            var pose = Quaternion.Inverse(viewCamera.transform.rotation) * transform.rotation;
            return new[] { pose.x, pose.y, pose.z, pose.w, Mathf.InverseLerp(MinimumZoom, OverviewZoom, zoom) };
        }

        internal void ApplyViewpoint(float[] pose)
        {
            ResetGesture();
            transform.rotation = viewCamera.transform.rotation * new Quaternion(pose[0], pose[1], pose[2], pose[3]).normalized;
            zoom = targetZoom = Mathf.Lerp(MinimumZoom, OverviewZoom, pose[4]);
        }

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
        private Coroutine focusTurn;

        private void Awake() => origin = transform.localPosition;

        public void Face(Vector3 direction)
        {
            if (direction.sqrMagnitude < Mathf.Epsilon) return;
            Vector3 facing = transform.TransformDirection(direction.normalized);
            transform.rotation = Quaternion.FromToRotation(facing, -viewCamera.transform.forward) * transform.rotation;
            velocity = Vector2.zero;
        }

        internal void RevealArrival()
        {
            if (pointer.HasValue || TravelProgress.HasValue || focusTurn != null) return;
            var restingPose = transform.rotation;
            transform.rotation = Quaternion.AngleAxis(-23f, viewCamera.transform.up) * restingPose;
            float restingZoom = targetZoom;
            zoom = targetZoom = Mathf.Lerp(restingZoom, OverviewZoom, .55f);
            focusTurn = StartCoroutine(RotateToPlace(restingPose, 1.55f, restingZoom));
        }

        internal void FocusPlace(Vector3 localPoint)
        {
            StartFocusTurn(RotationForPlace(transform.TransformVector(localPoint), transform.position));
        }

        private void StartFocusTurn(Quaternion rotation)
        {
            CancelFocusTurn();
            velocity = Vector2.zero;
            float duration = Mathf.Lerp(.26f, .58f, Quaternion.Angle(transform.rotation, rotation) / 180f);
            focusTurn = StartCoroutine(RotateToPlace(rotation, duration));
        }

        internal void FocusDecoration(int index, bool showSelection)
        {
            Transform model = placedDecorations.GetChild(index);
            focusModel = model;
            FocusedDecoration = showSelection ? model : null;
            focusMeshes = model.GetComponentsInChildren<Renderer>();
            var bounds = focusMeshes.Length > 0 ? focusMeshes[0].bounds : new Bounds(model.position, Vector3.zero);
            for (int i = 1; i < focusMeshes.Length; i++) bounds.Encapsulate(focusMeshes[i].bounds);
            var radial = bounds.center - transform.position;
            GetZoomDimensions(out float halfHeight, out float detailRadius);
            var originalPose = Matrix4x4.TRS(transform.position, transform.rotation, Vector3.one).inverse;

            // Measure the decoration as it will look facing the camera, even if it starts on the far side.
            float ProjectedSize(float atZoom, out Quaternion rotation)
            {
                float scale = detailRadius * Mathf.Pow(overviewRatio, atZoom) / transform.localScale.x;
                var position = LocalPositionAtZoom(atZoom, halfHeight);
                if (transform.parent) position = transform.parent.TransformPoint(position);
                rotation = RotationForPlace(radial * scale, position);
                var poseChange = Matrix4x4.TRS(position, rotation, Vector3.one * scale) * originalPose;
                if (!TryGetScreenBounds(focusMeshes, viewCamera, out var rect, poseChange)) return 0f;
                return Mathf.Max(rect.width, rect.height) / Mathf.Min(viewCamera.pixelWidth, viewCamera.pixelHeight);
            }

            const float desiredSize = .25f;
            targetZoom = zoom;
            float size = ProjectedSize(zoom, out var end);
            if (size > 0f && (size < .20f || size > .30f))
            {
                float near = size < desiredSize ? MinimumZoom : zoom;
                float far = size < desiredSize ? zoom : OverviewZoom;
                for (int step = 0; step < 8; step++)
                {
                    float mid = (near + far) * .5f;
                    if (ProjectedSize(mid, out _) > desiredSize) near = mid;
                    else far = mid;
                }
                targetZoom = (near + far) * .5f;
                ProjectedSize(targetZoom, out end);
            }
            StartFocusTurn(end);
        }

        internal void ReleaseDecoration()
        {
            CancelFocusTurn();
            FocusedDecoration = null;
            focusModel = null;
            focusMeshes = Array.Empty<Renderer>();
        }

        internal static bool TryGetScreenBounds(IReadOnlyList<Renderer> meshes, Camera camera, out Rect rect,
            Matrix4x4? poseChange = null)
        {
            var min = Vector2.positiveInfinity;
            var max = Vector2.negativeInfinity;
            for (int m = 0; m < meshes.Count; m++)
            {
                var mesh = meshes[m];
                if (!mesh || !mesh.enabled) continue;
                var box = mesh.localBounds;
                var matrix = mesh.localToWorldMatrix;
                if (poseChange.HasValue) matrix = poseChange.Value * matrix;
                for (int i = 0; i < 8; i++)
                {
                    var corner = new Vector3((i & 1) == 0 ? box.min.x : box.max.x,
                        (i & 2) == 0 ? box.min.y : box.max.y, (i & 4) == 0 ? box.min.z : box.max.z);
                    Vector2 point = camera.WorldToScreenPoint(matrix.MultiplyPoint3x4(corner));
                    min = Vector2.Min(min, point);
                    max = Vector2.Max(max, point);
                }
            }
            rect = Rect.MinMaxRect(min.x, min.y, max.x, max.y);
            return min.x <= max.x;
        }

        private Quaternion RotationForPlace(Vector3 radial, Vector3 position)
        {
            var front = position - viewCamera.transform.forward * radial.magnitude;
            float depth = viewCamera.WorldToViewportPoint(front).z;
            var aim = viewCamera.ViewportToWorldPoint(new Vector3(.5f, .54f, depth));
            return Quaternion.FromToRotation(radial, aim - position) * transform.rotation;
        }

        private System.Collections.IEnumerator RotateToPlace(Quaternion end, float duration, float? endZoom = null)
        {
            var start = transform.rotation;
            float startZoom = zoom;
            for (float t = 0; t < 1; t += Time.unscaledDeltaTime / duration)
            {
                float progress = Mathf.SmoothStep(0, 1, t);
                transform.rotation = Quaternion.Slerp(start, end, progress);
                if (endZoom.HasValue)
                    zoom = targetZoom = Mathf.Lerp(startZoom, endZoom.Value, progress);
                yield return null;
            }
            transform.rotation = end;
            if (endZoom.HasValue) zoom = targetZoom = endZoom.Value;
            focusTurn = null;
        }

        private void CancelFocusTurn()
        {
            if (focusTurn != null) StopCoroutine(focusTurn);
            focusTurn = null;
        }

        internal bool TryNoteScreenPoint(Vector3? direction, out Vector2 screen)
        {
            Vector3 position = direction.HasValue ? transform.TransformPoint(direction.Value) : transform.position;
            Vector3 projected = viewCamera.WorldToScreenPoint(position);
            screen = projected;
            if (direction.HasValue && focusModel && TryGetScreenBounds(focusMeshes, viewCamera, out var bounds))
                screen = new Vector2(bounds.center.x, bounds.yMax);
            return projected.z > 0f && (!direction.HasValue ||
                Vector3.Dot(position - transform.position, viewCamera.transform.position - position) > 0f);
        }

        private void Turn(Vector2 delta)
        {
            Vector3 axis = viewCamera.transform.right * delta.x + viewCamera.transform.up * delta.y;
            float degrees = axis.magnitude;
            if (degrees > 0f)
            {
                transform.rotation = Quaternion.AngleAxis(degrees, axis / degrees) * transform.rotation;
                Turned?.Invoke(new Vector2(-delta.y, delta.x));
            }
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
                {
                    grabbing = TryGrab?.Invoke(pressDirection, true) == true;
                    if (!grabbing && pressedDecoration && pressedDecoration.parent == placedDecorations)
                    {
                        consumedHold = true;
                        DecorationHeld?.Invoke(pressedDecoration.GetSiblingIndex());
                    }
                }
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
            if (Mathf.Abs(zoom - targetZoom) < .002f) zoom = targetZoom;
            GetZoomDimensions(out float halfHeight, out float detailRadius);
            float visibleZoom = Mathf.Lerp(zoom, OverviewZoom, TravelProgress.GetValueOrDefault());
            transform.localScale = Vector3.one * (detailRadius * Mathf.Pow(overviewRatio, visibleZoom));
            transform.localPosition = LocalPositionAtZoom(visibleZoom, halfHeight);
        }

        private float MinimumZoom => Mathf.Log(maximumDetailScale) / Mathf.Log(overviewRatio);

        private Vector3 LocalPositionAtZoom(float value, float halfHeight) =>
            origin + Vector3.down * ((1f - Mathf.Clamp01(value)) * halfHeight * .23f);

        private void GetZoomDimensions(out float halfHeight, out float detailRadius)
        {
            float distance = Vector3.Dot(transform.position - viewCamera.transform.position, viewCamera.transform.forward);
            halfHeight = viewCamera.orthographic ? viewCamera.orthographicSize :
                distance * Mathf.Tan(viewCamera.fieldOfView * Mathf.Deg2Rad * .5f);
            float width = halfHeight * viewCamera.aspect;
            detailRadius = Mathf.Min(halfHeight * .88f, width * 1.63f);
            overviewRatio = Mathf.Min(halfHeight * .56f, width * .81f) / detailRadius;
        }

        private Transform DecorationRoot(GameObject hit)
        {
            if (!placedDecorations || !hit || hit.transform == placedDecorations || !hit.transform.IsChildOf(placedDecorations)) return null;
            var root = hit.transform;
            while (root.parent != placedDecorations) root = root.parent;
            return root;
        }

        private bool TrySurface(PointerEventData e, out Vector3 direction)
        {
            var hit = e.pointerCurrentRaycast;
            direction = transform.InverseTransformPoint(hit.worldPosition).normalized;
            return !SystemUI.PopupCapturesInput && (hit.gameObject == gameObject || DecorationRoot(hit.gameObject));
        }

        public void OnPointerDown(PointerEventData e)
        {
            if (TravelProgress.HasValue || e.button != PointerEventData.InputButton.Left || SystemUI.PopupCapturesInput) return;
            if (FocusedDecoration) CancelFocusTurn();
            else ReleaseDecoration();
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
                consumedHold = false;
                var hit = e.pointerCurrentRaycast.gameObject;
                pressedDecoration = DecorationRoot(hit);
                if (TrySurface(e, out pressDirection))
                {
                    if (pressedDecoration) pressDirection = pressedDecoration.localPosition.normalized;
                    holdAt = Time.unscaledTime + .45f;
                }
            }
            velocity = Vector2.zero;
        }

        public void OnBeginDrag(PointerEventData e)
        {
            if (pointer != e.pointerId || usedPinch) return;
            e.eligibleForClick = false;
            holdAt = float.PositiveInfinity;
            if (grabbing || consumedHold) return;
            var start = e.pointerPressRaycast;
            grabbing = (start.gameObject == gameObject || pressedDecoration) && TryGrab?.Invoke(pressDirection, false) == true;
        }

        public void OnDrag(PointerEventData e)
        {
            if (consumedHold || SystemUI.PopupCapturesInput || (pointer != e.pointerId && secondPointer != e.pointerId)) return;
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
            if (usedPinch || grabbing || consumedHold) e.eligibleForClick = false;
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
            var decoration = DecorationRoot(e.pointerCurrentRaycast.gameObject);
            if (decoration != pressedDecoration) return;
            if (decoration)
            {
                if (TryTapDecoration?.Invoke(decoration.GetSiblingIndex()) == true) return;
            }
            SurfaceTapped?.Invoke(direction);
        }

        private void ScaleBy(float factor)
        {
            CancelFocusTurn();
            float logRatio = Mathf.Log(overviewRatio);
            targetZoom = Mathf.Clamp(targetZoom + Mathf.Log(factor) / logRatio, MinimumZoom, OverviewZoom);
        }

        public void OnScroll(PointerEventData e)
        {
            if (TravelProgress.HasValue || pointer.HasValue || SystemUI.PopupCapturesInput || Mathf.Approximately(e.scrollDelta.y, 0f)) return;
            ScaleBy(Mathf.Exp(Mathf.Clamp(e.scrollDelta.y, -12f, 12f) * .025f));
        }

        public void ToggleDistance()
        {
            if (TravelProgress.HasValue) return;
            CancelFocusTurn();
            targetZoom = targetZoom < .5f ? OverviewZoom : 0f;
        }

        private void OnDisable()
        {
            ReleaseDecoration();
            ResetGesture();
        }

        private void ResetGesture()
        {
            CancelFocusTurn();
            holdAt = float.PositiveInfinity;
            if (grabbing) EndGrab?.Invoke(false);
            secondPointer = null;
            navigating = false;
            pointer = null;
            grabbing = false;
            pressedDecoration = null;
            consumedHold = false;
            velocity = Vector2.zero;
        }
    }
}
