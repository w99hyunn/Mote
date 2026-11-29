using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace DoHwa.UI
{
    public sealed class ChatComposerInput : TMP_InputField
    {
        [SerializeField] private Button sendButton;
#if UNITY_ANDROID && !UNITY_EDITOR
        private bool ownsKeyboardOptions, previousConsume;
#endif

        internal const int MaxLength = 1000;
        private string previousDraft;

        protected override void OnEnable()
        {
            base.OnEnable();
            onValueChanged.AddListener(HandleReturn);
        }

        private void HandleReturn(string value)
        {
            if (lineType != LineType.MultiLineNewline) return;
            int newline = value.IndexOf('\n');
            if (newline >= 0)
            {
                string draft = value.Replace("\n", "");
                bool submitted = draft == previousDraft && value.Length == draft.Length + 1;
                SetTextWithoutNotify(draft);
                if (submitted) onSubmit.Invoke(draft);
            }
            if (text.Length > MaxLength) SetTextWithoutNotify(text.Substring(0, MaxLength));
            previousDraft = text;
        }

        public override void OnSelect(BaseEventData e)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (lineType == LineType.MultiLineNewline && !ownsKeyboardOptions)
            {
                previousConsume = TouchScreenKeyboard.Android.consumesOutsideTouches;
                TouchScreenKeyboard.Android.consumesOutsideTouches = false;
                ownsKeyboardOptions = true;
            }
#endif
            previousDraft = text;
            base.OnSelect(e);
        }

        public override void OnDeselect(BaseEventData e)
        {
            if (isFocused && lineType == LineType.MultiLineNewline && e is PointerEventData pointer)
            {
                var hit = pointer.pointerCurrentRaycast.gameObject;
                if (hit && sendButton && hit.transform.IsChildOf(sendButton.transform))
                {
                    Canvas.preWillRenderCanvases -= RestoreSelection;
                    Canvas.preWillRenderCanvases += RestoreSelection;
                    return;
                }
            }
            ReleaseKeyboardOptions();
            base.OnDeselect(e);
        }

        private void RestoreSelection()
        {
            Canvas.preWillRenderCanvases -= RestoreSelection;
            var events = EventSystem.current;
            if (isFocused && events && (!events.currentSelectedGameObject ||
                events.currentSelectedGameObject == sendButton.gameObject))
                events.SetSelectedGameObject(gameObject);
        }

        protected override void OnDisable()
        {
            ReleaseKeyboardOptions();
            onValueChanged.RemoveListener(HandleReturn);
            base.OnDisable();
        }

        private void ReleaseKeyboardOptions()
        {
            Canvas.preWillRenderCanvases -= RestoreSelection;
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!ownsKeyboardOptions) return;
            TouchScreenKeyboard.Android.consumesOutsideTouches = previousConsume;
            ownsKeyboardOptions = false;
#endif
        }
    }
}
