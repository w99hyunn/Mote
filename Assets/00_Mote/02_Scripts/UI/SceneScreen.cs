using UnityEngine;
using UnityEngine.EventSystems;

namespace Mote.UI
{
    public class SceneScreen : MonoBehaviour
    {
        [SerializeField] private EventSystem inputSystem;
        [SerializeField] private AudioListener audioListener;
        [SerializeField] private LoginUtilityPanel utilities;
        internal static SceneScreen Current { get; private set; }
        internal System.Func<bool> BackHandler { private get; set; }

        internal bool TryHandleBack() =>
            (utilities && utilities.isActiveAndEnabled && utilities.CloseTopPopup()) || BackHandler?.Invoke() == true;

        protected virtual void OnEnable() => Current = this;
        protected virtual void OnDisable()
        {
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
