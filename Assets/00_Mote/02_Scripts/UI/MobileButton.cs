using UnityEngine;
using UnityEngine.UI;

namespace DoHwa.UI
{
    public sealed class MobileButton : Button
    {
        [SerializeField] private Animation pressFeedback;
        private const string Hold = "Hold";
        private const int PressedFrame = 4;
        private bool wasPressed;
        [SerializeField] private GameObject progress;
        [SerializeField] private Graphic[] progressContent;
        private bool[] visibleBeforeProgress;
        private float previousAlpha;
        [SerializeField] private CanvasGroup visualGroup;
        private ColorBlock previousColors;
        internal bool IsWorking => progress && progress.activeSelf;

        internal static void SetWorking(Button button, bool working)
        {
            if (button && button is MobileButton mobile && mobile.progress) mobile.ShowProgress(working);
        }

        internal void SetAvailable(bool available)
        {
            interactable = available;
            visualGroup.alpha = available || IsWorking ? 1f : .54f;
        }

        private void ShowProgress(bool working)
        {
            if (working == progress.activeSelf) return;
            if (working)
            {
                previousColors = colors;
                var workingColors = colors;
                workingColors.disabledColor = workingColors.normalColor;
                colors = workingColors;
                if (visualGroup) { previousAlpha = visualGroup.alpha; visualGroup.alpha = 1f; }
                visibleBeforeProgress = new bool[progressContent.Length];
                for (int i = 0; i < progressContent.Length; i++)
                {
                    var item = progressContent[i].gameObject;
                    visibleBeforeProgress[i] = item.activeSelf;
                    item.SetActive(false);
                }
            }
            else if (visibleBeforeProgress != null)
            {
                for (int i = 0; i < progressContent.Length; i++)
                    progressContent[i].gameObject.SetActive(visibleBeforeProgress[i]);
                visibleBeforeProgress = null;
                colors = previousColors;
                if (visualGroup) visualGroup.alpha = previousAlpha;
            }
            progress.SetActive(working);
        }

        protected override void Awake()
        {
            base.Awake();
            if (progress && !visualGroup) TryGetComponent<CanvasGroup>(out visualGroup);
            if (!pressFeedback) return;
            var clip = pressFeedback.clip;
            // The prefix holds its last pose while the pointer stays down.
            pressFeedback.AddClip(clip, Hold, 0, PressedFrame);
            pressFeedback[Hold].wrapMode = WrapMode.ClampForever;
        }

        protected override void DoStateTransition(SelectionState state, bool instant)
        {
            base.DoStateTransition(state, instant);
            if (!pressFeedback || !pressFeedback.isActiveAndEnabled || pressFeedback[Hold] == null) return;
            bool pressed = state == SelectionState.Pressed;
            if (pressed == wasPressed) return;
            wasPressed = pressed;
            if (state == SelectionState.Disabled)
            {
                ResetFeedback();
                return;
            }

            var clip = pressFeedback.clip;
            string name = pressed ? Hold : clip.name;
            pressFeedback.Play(name);
            var playback = pressFeedback[name];
            playback.time = pressed ? 0f : PressedFrame / clip.frameRate;
        }

        protected override void OnDisable()
        {
            base.OnDisable();
            ResetFeedback();
        }

        private void ResetFeedback()
        {
            wasPressed = false;
            if (!pressFeedback || !pressFeedback.isPlaying) return;
            pressFeedback.Play(pressFeedback.clip.name);
            pressFeedback.Rewind();
            pressFeedback.Sample();
            pressFeedback.Stop();
        }
    }
}
