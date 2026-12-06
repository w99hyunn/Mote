using UnityEngine;
using UnityEngine.UI;

namespace Mote.UI
{
    public class MobileButton : Button
    {
        [SerializeField] private Animation pressFeedback;
        private SelectablePressMotion pressMotion;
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
            pressMotion.Initialize(pressFeedback);
        }

        protected override void DoStateTransition(SelectionState state, bool instant)
        {
            base.DoStateTransition(state, instant);
            pressMotion.Apply(state == SelectionState.Pressed, state == SelectionState.Disabled);
        }

        protected override void OnDisable()
        {
            base.OnDisable();
            pressMotion.Reset();
        }
    }

    internal struct SelectablePressMotion
    {
        private const string Hold = "Hold";
        private const int PressedFrame = 4;
        private Animation feedback;
        private bool wasPressed;
        private bool motionStarted;

        internal void Initialize(Animation animation)
        {
            feedback = animation;
            if (!feedback || !feedback.clip) return;
            // Hold the compressed pose until the pointer is released.
            feedback.AddClip(feedback.clip, Hold, 0, PressedFrame);
            feedback[Hold].wrapMode = WrapMode.ClampForever;
        }

        internal void Apply(bool pressed, bool disabled)
        {
            if (!feedback || !feedback.isActiveAndEnabled || feedback[Hold] == null) return;
            if (disabled)
            {
                Reset();
                return;
            }
            if (pressed == wasPressed) return;
            wasPressed = pressed;
            var clip = feedback.clip;
            string name = pressed ? Hold : clip.name;
            motionStarted = feedback.Play(name);
            feedback[name].time = pressed ? 0f : PressedFrame / clip.frameRate;
        }

        internal void Reset()
        {
            wasPressed = false;
            if (!motionStarted || !feedback || !feedback.clip) return;
            motionStarted = false;
            feedback.Stop();
            feedback.clip.SampleAnimation(feedback.gameObject, 0f);
        }
    }
}
