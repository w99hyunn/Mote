using System;
using System.Threading;
using System.Threading.Tasks;
using TMPro;
using UnityEngine;

namespace Mote.Planet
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
        [SerializeField] private UnityEngine.UI.Button favoriteButton;
        [SerializeField] private UnityEngine.UI.Image favoriteGlyph;
        [SerializeField] private Sprite favoriteOff, favoriteOn;
        [SerializeField] private Color favoriteTint = new Color32(255, 212, 118, 255);
        [SerializeField] private Animation favoriteReveal, favoriteFlight;
        private readonly Vector3[] handleCorners = new Vector3[4];

        internal string VisitedHandle => visitedHandle.text;

        internal void SetFavorite(bool available, bool selected)
        {
            if (!favoriteButton) return;
            bool appearing = available && !favoriteButton.gameObject.activeSelf;
            favoriteButton.gameObject.SetActive(available);
            if (!available) return;
            favoriteGlyph.color = selected ? favoriteTint : visitedHandle.color;
            favoriteGlyph.sprite = selected ? favoriteOn : favoriteOff;
            if (appearing) PlayFromStart(favoriteReveal);
        }

        internal void PlayFavoriteFlight() => PlayFromStart(favoriteFlight);

        private static void PlayFromStart(Animation animation)
        {
            animation.Play();
            animation.Rewind();
            animation.Sample();
        }

        private void BeginHandleTravel()
        {
            SetFavorite(false, false);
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
            rect.SetParent(travelHandleAnchor, false);
            rect.SetAsFirstSibling();
            rect.localScale = Vector3.one;
            travelHandleCanvas.gameObject.SetActive(false);
        }

        private void LateUpdate()
        {
            if (globe.TravelProgress.HasValue) SyncTravelHandle();
        }

        internal void ClearVisitedHandle()
        {
            SetFavorite(false, false);
            visitedHandle.text = string.Empty;
            visitedHandle.gameObject.SetActive(false);
        }

        internal async Task PlayAsync(
            Func<Task<(PlanetData planet, string handle)>> readDestination,
            Action<PlanetData> applyPlanet, float[] viewpoint = null)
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
                if (viewpoint != null) globe.ApplyViewpoint(viewpoint);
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
