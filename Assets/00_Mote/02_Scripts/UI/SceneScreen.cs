using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Mote.UI
{
    public class SceneScreen : MonoBehaviour
    {
        [SerializeField] private EventSystem inputSystem;
        [SerializeField] private AudioListener audioListener;
        [SerializeField] private LoginUtilityPanel utilities;
        [SerializeField] private Volume worldVolume;
        private DepthOfField depthOfField;
        private float distanceBlurRadius, distanceBlurWeight = 1f;
        private bool distanceBlurEnabled;
        internal static SceneScreen Current { get; private set; }
        internal System.Func<bool> BackHandler { private get; set; }

        internal bool TryHandleBack() =>
            (utilities && utilities.isActiveAndEnabled && utilities.CloseTopPopup()) || BackHandler?.Invoke() == true;

        protected virtual void OnEnable()
        {
            Current = this;
            if (worldVolume && worldVolume.profile.TryGet<DepthOfField>(out var effect))
            {
                if (depthOfField != effect) distanceBlurRadius = effect.gaussianMaxRadius.value;
                depthOfField = effect;
                SetDistanceBlur(DisplaySettingsPanel.DistanceBlurEnabled);
                DisplaySettingsPanel.DistanceBlurChanged += SetDistanceBlur;
            }
        }

        private void SetDistanceBlur(bool enabled)
        {
            distanceBlurEnabled = enabled;
            ApplyDistanceBlur();
        }

        internal void SetDistanceBlurWeight(float weight)
        {
            if (distanceBlurWeight == weight) return;
            distanceBlurWeight = weight;
            ApplyDistanceBlur();
        }

        private void ApplyDistanceBlur()
        {
            if (!depthOfField) return;
            depthOfField.active = distanceBlurEnabled && distanceBlurWeight > 0f;
            if (depthOfField.active)
                depthOfField.gaussianMaxRadius.value = distanceBlurRadius * distanceBlurWeight;
        }
        protected virtual void OnDisable()
        {
            DisplaySettingsPanel.DistanceBlurChanged -= SetDistanceBlur;
            if (Current == this) Current = null;
        }

        internal (bool input, bool audio) Suspend()
        {
            var previous = (inputSystem.enabled, audioListener.enabled);
            inputSystem.enabled = false;
            audioListener.enabled = false;
            return previous;
        }

        internal void Restore((bool input, bool audio) previous)
        {
            inputSystem.enabled = previous.input;
            audioListener.enabled = previous.audio;
        }

        internal virtual async Awaitable ReleaseContentAsync() => await Awaitable.MainThreadAsync();

        internal System.Threading.Tasks.Task Preparation { private get; set; }

        internal virtual async Awaitable PrepareForRevealAsync()
        {
            await Awaitable.NextFrameAsync(destroyCancellationToken);
            if (Preparation != null) await Preparation;
        }
    }
}
