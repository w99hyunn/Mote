using System;
using System.Threading;
using System.Threading.Tasks;
using TMPro;
using UnityEngine;

namespace DoHwa.Planet
{
    public sealed class PlanetTravel : MonoBehaviour
    {
        [SerializeField] private PlanetView globe;
        [SerializeField] private Camera planetCamera;
        [SerializeField] private Material travelBlurMaterial;
        [SerializeField] private PlanetTravelMotion travelMotion;
        [SerializeField] private TMP_Text visitedHandle;
        [SerializeField] private RectTransform travelHandleAnchor;
        [SerializeField] private Canvas travelHandleCanvas;
        private readonly Vector3[] handleCorners = new Vector3[4];

        private void BeginHandleTravel()
        {
            travelHandleCanvas.gameObject.SetActive(true);
            var rect = visitedHandle.rectTransform;
            rect.SetParent(travelHandleCanvas.transform, false);
            rect.anchorMin = rect.anchorMax = new Vector2(.5f, .5f);
            rect.pivot = travelHandleAnchor.pivot;
            SyncTravelHandle();
        }

        private void SyncTravelHandle()
        {
            var target = (RectTransform)travelHandleCanvas.transform;
            travelHandleAnchor.GetWorldCorners(handleCorners);
            // The HUD is a screen-space overlay. Its world corners are screen pixels.
            RectTransformUtility.ScreenPointToLocalPointInRectangle(target, handleCorners[0], planetCamera, out var lower);
            RectTransformUtility.ScreenPointToLocalPointInRectangle(target, handleCorners[2], planetCamera, out var upper);
            var rect = visitedHandle.rectTransform;
            var size = travelHandleAnchor.rect.size;
            if (size.x <= 0 || size.y <= 0) return;
            rect.sizeDelta = size;
            rect.localScale = new Vector3((upper.x - lower.x) / size.x, (upper.y - lower.y) / size.y, 1);
            rect.anchoredPosition = lower + Vector2.Scale(upper - lower, rect.pivot);
        }

        private void EndHandleTravel()
        {
            var rect = visitedHandle.rectTransform;
            rect.SetParent(travelHandleAnchor.parent, false);
            rect.SetSiblingIndex(travelHandleAnchor.GetSiblingIndex() + 1);
            rect.anchorMin = travelHandleAnchor.anchorMin;
            rect.anchorMax = travelHandleAnchor.anchorMax;
            rect.pivot = travelHandleAnchor.pivot;
            rect.sizeDelta = travelHandleAnchor.sizeDelta;
            rect.anchoredPosition3D = travelHandleAnchor.anchoredPosition3D;
            rect.localScale = travelHandleAnchor.localScale;
            travelHandleCanvas.gameObject.SetActive(false);
        }

        private void LateUpdate()
        {
            if (globe.TravelProgress.HasValue) SyncTravelHandle();
        }

        internal void ClearVisitedHandle()
        {
            visitedHandle.text = string.Empty;
            visitedHandle.gameObject.SetActive(false);
        }

        internal async Task PlayAsync(
            Func<Task<(PlanetData planet, string handle)>> readDestination,
            Action<PlanetData> applyPlanet)
        {
            var ct = destroyCancellationToken;
            using var blur = new PlanetTravelBlur(planetCamera, travelBlurMaterial);
            globe.BeginTravel();
            BeginHandleTravel();
            bool switched = false;
            try
            {
                var read = readDestination();
                await Task.WhenAll(read, AnimateTravel(blur, 0f, travelMotion.SwapTime, ct));
                ct.ThrowIfCancellationRequested();
                var (planet, handle) = await read;
                blur.RequestCapture();
                await Awaitable.EndOfFrameAsync(ct);
                ct.ThrowIfCancellationRequested();
                applyPlanet(planet);
                switched = true;
                if (planet.owner != PlanetApi.Player && !string.IsNullOrEmpty(handle))
                    ShowVisitedHandle(handle);
                await AnimateTravel(blur, travelMotion.SwapTime, travelMotion.Duration, ct);
            }
            finally
            {
                try
                {
                    if (!switched && !ct.IsCancellationRequested)
                        await AnimateTravel(blur, travelMotion.ReturnTime, travelMotion.Duration, ct, true);
                }
                finally
                {
                    if (this) EndHandleTravel();
                    if (globe) globe.SetTravelProgress(null);
                }
            }
        }

        private async Task AnimateTravel(PlanetTravelBlur blur, float start, float end, CancellationToken ct, bool recovering = false)
        {
            float time = start;
            float blurScale = recovering ? blur.Amount / Mathf.Max(.001f, travelMotion.BlurAt(start)) : 1f;
            do
            {
                globe.SetTravelProgress(travelMotion.ZoomAt(time));
                blur.Amount = travelMotion.BlurAt(time) * blurScale;
                blur.DepartureOpacity = recovering ? 0f : travelMotion.OldWorldAt(time);
                if (time >= end) return;
                await Awaitable.NextFrameAsync(ct);
                time = Mathf.Min(end, time + Mathf.Min(Time.unscaledDeltaTime, .08f));
            } while (true);
        }

        private void ShowVisitedHandle(string handle)
        {
            visitedHandle.text = "@" + handle;
            visitedHandle.gameObject.SetActive(true);
        }
    }
}
