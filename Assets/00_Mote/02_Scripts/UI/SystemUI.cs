using System;
using System.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace Mote.UI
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
        private Func<string,Task> saveHandle;
        private string originalHandle;
        private bool savingHandle;
        private static string HandleHint => MoteLocalization.Get("HandleRules");

        [Serializable]
        private struct ReportReason
        {
            public string code;
            public Toggle choice;
        }

        [SerializeField] private UiPanelReveal reportDialog;
        [SerializeField] private ToggleGroup reportReasons;
        [SerializeField] private ReportReason[] reportChoices;
        [SerializeField] private TMP_Text reportTitle, reportFeedback;
        [SerializeField] private Button reportSubmit, reportCancel;
        private Func<string,Task> sendReport;
        private bool sendingReport;

        private static SystemUI current;
        private static Action<SystemUI> pendingPopup;
        private UiPanelReveal visible;
        private GameObject previousSelection;
        private Action confirmed;
        [SerializeField] private Animation exitToast;
        private int revision;
        private int closedFrame = -1;
        internal static bool IsSceneTransitionVisible => current && current.loadingScreen.gameObject.activeInHierarchy;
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
            foreach (var reason in reportChoices)
                reason.choice.onValueChanged.AddListener(_ => RefreshReportSubmit());
            reportSubmit.onClick.AddListener(SubmitReport);
            var request = pendingPopup;
            pendingPopup = null;
            request?.Invoke(this);
        }

        private void OnDestroy()
        {
            if (current == this) current = null;
        }

        public static async Awaitable LoadSceneAsync(string scene, LoginPassage coveredPassage = null)
        {
            pendingPopup = null;
            await GameSupport.WaitUntilLoadedAsync();
            if (current.visible) current.Dismiss();
            await current.loadingScreen.LoadAsync(scene, coveredPassage);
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

        public static void EditHandle(string value, Func<string,Task> save) =>
            Present(ui =>
            {
                ui.originalHandle=value;
                ui.saveHandle=save;
                ui.savingHandle=false;
                ui.handleField.interactable=ui.handleCancel.interactable=true;
                ui.handleField.SetTextWithoutNotify(value.Length <= ui.handleField.characterLimit ? value : string.Empty);
                ui.ValidateHandle();
                ui.Open(ui.handleDialog,ui.handleCancel,null);
            });

        private void ValidateHandle()
        {
            var value=handleField.text.Trim().TrimStart('@').ToLowerInvariant();
            handleHint.text=HandleHint;
            handleSave.interactable=!savingHandle && value!=originalHandle &&
                System.Text.RegularExpressions.Regex.IsMatch(value,@"\A[a-z0-9_]{3,12}\z") &&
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
                handleHint.text=e is InvalidOperationException ? e.Message : MoteLocalization.Get("SaveFailed");
            }
            finally { if (this) MobileButton.SetWorking(handleSave, false); }
        }

        public static void Report(string title, Func<string,Task> submit) =>
            Present(ui => ui.OpenReport(title, submit));

        private void OpenReport(string title, Func<string,Task> submit)
        {
            reportTitle.text = title;
            reportFeedback.text = string.Empty;
            sendReport = submit;
            Open(reportDialog, reportCancel, null);
            reportReasons.SetAllTogglesOff(false);
            SetReportBusy(false);
        }

        private void RefreshReportSubmit() =>
            reportSubmit.interactable = !sendingReport && reportReasons.AnyTogglesOn();

        private void SetReportBusy(bool busy)
        {
            sendingReport = busy;
            foreach (var reason in reportChoices) reason.choice.interactable = !busy;
            reportCancel.interactable = !busy;
            MobileButton.SetWorking(reportSubmit, busy);
            RefreshReportSubmit();
        }

        private async void SubmitReport()
        {
            if (visible != reportDialog || visible.IsLeaving || !reportSubmit.interactable) return;
            var choice = reportReasons.GetFirstActiveToggle();
            var selected = Array.Find(reportChoices, reason => reason.choice == choice);
            if (selected.code == null) return;
            int token = revision;
            reportFeedback.text = string.Empty;
            SetReportBusy(true);
            try { await sendReport(selected.code); }
            catch (Exception)
            {
                if (!this || revision != token) return;
                SetReportBusy(false);
                reportFeedback.text = MoteLocalization.Get("ReportSubmitFailed");
                return;
            }
            if (!this || revision != token) return;
            SetReportBusy(false);
            sendReport = null;
            OpenNotice(reportTitle.text, MoteLocalization.Get("ReportSubmitted"));
        }

        public static void ShowLanguage() => Present(ui => ui.Open(ui.language, ui.languageButton, null));

        public static void ShowNotices() =>
            Present(ui => ui.OpenNotice(MoteLocalization.Get("Notices"), MoteLocalization.Get("NoNotices")));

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
#if UNITY_ANDROID && !UNITY_EDITOR
            if (System.Threading.Interlocked.Exchange(ref pendingBack, 0) == 0) return;
#else
            if (Keyboard.current?.escapeKey.wasPressedThisFrame != true) return;
#endif
            if (TryHandleBack())
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                exitDeadline = 0;
#endif
                return;
            }

#if UNITY_ANDROID && !UNITY_EDITOR
            HandleExitBack();
#endif
        }

        private bool TryHandleBack()
        {
            if (loadingScreen.gameObject.activeInHierarchy ||
                TouchScreenKeyboard.visible || KeyboardViewport.BottomFraction > 0f)
                return true;
            if (visible)
            {
                ClosePopup();
                return true;
            }
            if (closedFrame == Time.frameCount) return true;

            var screen = SceneScreen.Current;
            return screen && screen.TryHandleBack();
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        [UnityEngine.Scripting.Preserve]
        private sealed class AndroidBackListener : AndroidJavaProxy
        {
            internal AndroidBackListener() : base("com.openframe.mote.MoteGameActivity$BackListener") { }

            [UnityEngine.Scripting.Preserve]
            public void pressed() => System.Threading.Interlocked.Exchange(ref pendingBack, 1);
        }

        private static int pendingBack;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void ListenForAndroidBack()
        {
            var activity = UnityEngine.Android.AndroidApplication.currentActivity;
            activity.Call("setBackListener", new AndroidBackListener());
        }

        private double exitDeadline;

        private void OnApplicationPause(bool paused)
        {
            if (!paused) return;
            exitDeadline = 0;
            System.Threading.Interlocked.Exchange(ref pendingBack, 0);
        }

        private void HandleExitBack()
        {
            double now = Time.realtimeSinceStartupAsDouble;
            if (exitDeadline > now)
            {
                exitDeadline = 0;
                var activity = UnityEngine.Android.AndroidApplication.currentActivity;
                if (activity == null)
                {
                    Application.Quit();
                    return;
                }

                activity.Call("runOnUiThread", new AndroidJavaRunnable(() => activity.Call("finish")));
                return;
            }

            exitDeadline = now + 2;
            exitToast.Stop();
            exitToast.Play();
        }
#endif

        public async void ClosePopup()
        {
            if (!visible || visible.IsLeaving || visible==handleDialog && savingHandle || visible==reportDialog && sendingReport) return;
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
            sendReport=null;
            confirmed = null;
            closedFrame = Time.frameCount;
            if (EventSystem.current) EventSystem.current.SetSelectedGameObject(previousSelection ? previousSelection : null);
            previousSelection = null;
        }

    }
}
