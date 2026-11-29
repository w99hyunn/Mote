using System;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace DoHwa.UI
{
    public sealed class SystemUI : MonoBehaviour
    {
        [SerializeField] private UiSceneTransition loadingScreen;
        [SerializeField] private UiPanelReveal notice;
        [SerializeField] private TMP_Text noticeTitle;
        [SerializeField] private TMP_Text noticeBody;
        [SerializeField] private Button noticeButton;
        [SerializeField] private UiPanelReveal confirmation;
        [SerializeField] private TMP_Text confirmationTitle;
        [SerializeField] private TMP_Text confirmationBody;
        [SerializeField] private TMP_Text confirmationLabel;
        [SerializeField] private Button cancelButton;

        [SerializeField] private UiPanelReveal language;
        [SerializeField] private Button languageButton;

        [SerializeField] private UiPanelReveal handleDialog;
        [SerializeField] private TMP_InputField handleField;
        [SerializeField] private TMP_Text handleHint;
        [SerializeField] private Button handleSave, handleCancel;
        private Func<string,System.Threading.Tasks.Task> saveHandle;
        private string originalHandle;
        private bool savingHandle;
        private const string HandleHint = "영문 소문자, 숫자, 밑줄로 3~24자";

        private static SystemUI current;
        private static Action<SystemUI> pendingPopup;
        private UiPanelReveal visible;
        private GameObject previousSelection;
        private Action confirmed;
        [SerializeField] private Animation exitToast;
        private int revision;
        private int closedFrame = -1;
        private string defaultTitle;
        private string defaultBody;
        public static bool PopupCapturesInput => current && (current.visible || current.closedFrame == Time.frameCount);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetState()
        {
            current = null;
            pendingPopup = null;
        }

        private void Awake()
        {
            current = this;
            handleField.onValueChanged.AddListener(_ => ValidateHandle());
            handleSave.onClick.AddListener(SaveHandle);
            defaultTitle = noticeTitle.text;
            defaultBody = noticeBody.text;
            var request = pendingPopup;
            pendingPopup = null;
            request?.Invoke(this);
        }

        private void OnDestroy()
        {
            if (current == this) current = null;
        }

        public static async Awaitable LoadSceneAsync(string scene)
        {
            pendingPopup = null;
            await GameSupport.WaitUntilLoadedAsync();
            if (current.visible) current.Dismiss();
            await current.loadingScreen.LoadAsync(scene);
        }

        private static void Present(Action<SystemUI> request)
        {
            if (current)
            {
                request(current);
                return;
            }
            pendingPopup = request;
            GameSupport.EnsureLoaded();
        }

        public static void EditHandle(string value, Func<string,System.Threading.Tasks.Task> save) =>
            Present(ui =>
            {
                ui.originalHandle=value;
                ui.saveHandle=save;
                ui.savingHandle=false;
                ui.handleField.interactable=ui.handleCancel.interactable=true;
                ui.handleField.SetTextWithoutNotify(value);
                ui.ValidateHandle();
                ui.Open(ui.handleDialog,ui.handleCancel,null);
            });

        private void ValidateHandle()
        {
            var value=handleField.text.Trim().TrimStart('@').ToLowerInvariant();
            handleHint.text=HandleHint;
            handleSave.interactable=!savingHandle && value!=originalHandle &&
                System.Text.RegularExpressions.Regex.IsMatch(value,@"\A[a-z0-9_]{3,24}\z") &&
                !value.StartsWith("mote_",StringComparison.Ordinal);
        }

        private async void SaveHandle()
        {
            if(visible!=handleDialog || savingHandle || !handleSave.interactable)return;
            int token=revision;
            savingHandle=true;
            MobileButton.SetWorking(handleSave, true);
            handleField.interactable=handleCancel.interactable=handleSave.interactable=false;
            try
            {
                await saveHandle(handleField.text.Trim().TrimStart('@').ToLowerInvariant());
                if(this && revision==token){savingHandle=false;ClosePopup();}
            }
            catch(Exception e)
            {
                if(!this || revision!=token)return;
                savingHandle=false;
                handleField.interactable=handleCancel.interactable=true;
                ValidateHandle();
                handleHint.text=e is InvalidOperationException ? e.Message : "저장하지 못했어요. 다시 시도해 주세요.";
            }
            finally { if (this) MobileButton.SetWorking(handleSave, false); }
        }

        public static void ShowLanguage() => Present(ui => ui.Open(ui.language, ui.languageButton, null));

        public static void ShowNotices() =>
            Present(ui => ui.OpenNotice(ui.defaultTitle, ui.defaultBody));

        public static void ShowNotice(string title, string message) =>
            Present(ui => ui.OpenNotice(title, message));

        private void OpenNotice(string title, string message)
        {
            noticeTitle.text = title;
            noticeBody.text = message;
            Open(notice, noticeButton, null);
        }

        public static void Confirm(string title, string message, string label, Action action) =>
            Present(ui => ui.OpenConfirmation(title, message, label, action));

        private void OpenConfirmation(string title, string message, string label, Action action)
        {
            confirmationTitle.text = title;
            confirmationBody.text = message;
            confirmationLabel.text = label;
            Open(confirmation, cancelButton, action);
        }

        private void Open(UiPanelReveal panel, Button firstButton, Action action)
        {
            revision++;
            var events = EventSystem.current;
            if (!visible && events) previousSelection = events.currentSelectedGameObject;
            if (visible && visible != panel) visible.gameObject.SetActive(false);
            visible = panel;
            confirmed = action;
            if (panel.gameObject.activeSelf) panel.Replay();
            else panel.gameObject.SetActive(true);
            if (panel == handleDialog) ApplyKeyboardInset();
            if (events) events.SetSelectedGameObject(firstButton.gameObject);
        }

        private void OnEnable() => KeyboardViewport.Changed += ApplyKeyboardInset;
        private void OnDisable() => KeyboardViewport.Changed -= ApplyKeyboardInset;

        private void ApplyKeyboardInset()
        {
            if (handleDialog.gameObject.activeInHierarchy)
                KeyboardViewport.SetBottom((RectTransform)handleDialog.transform, KeyboardViewport.BottomFraction);
        }

        private void Update()
        {
            if (visible && Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame)
                ClosePopup();
        }

        internal static void ConsumeBack()
        {
            if (!current) return;
            current.closedFrame = Time.frameCount;
#if UNITY_ANDROID && !UNITY_EDITOR
            current.exitDeadline = 0;
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private double exitDeadline;

        private void OnApplicationPause(bool paused)
        {
            if (paused) exitDeadline = 0;
        }

        private void LateUpdate()
        {
            if (Keyboard.current?.escapeKey.wasPressedThisFrame != true) return;
            if (PopupCapturesInput || loadingScreen.gameObject.activeInHierarchy ||
                TouchScreenKeyboard.visible || KeyboardViewport.BottomFraction > 0f)
            {
                exitDeadline = 0;
                return;
            }

            double now = Time.realtimeSinceStartupAsDouble;
            if (exitDeadline > now)
            {
                exitDeadline = 0;
                Application.Quit();
                return;
            }

            exitDeadline = now + 2;
            exitToast.Stop();
            exitToast.Play();
        }
#endif

        public async void ClosePopup()
        {
            if (!visible || visible.IsLeaving || visible==handleDialog && savingHandle) return;
            int closing = ++revision;
            confirmed = null;
            await visible.HideAsync();
            if (this && closing == revision) Dismiss();
        }

        public void Accept()
        {
            if (!visible || visible.IsLeaving) return;
            var action = confirmed;
            Dismiss();
            action?.Invoke();
        }

        private void Dismiss()
        {
            revision++;
            visible.gameObject.SetActive(false);
            visible = null;
            saveHandle=null;
            confirmed = null;
            closedFrame = Time.frameCount;
            if (EventSystem.current) EventSystem.current.SetSelectedGameObject(previousSelection ? previousSelection : null);
            previousSelection = null;
        }

    }
}
