using System;
using System.Text.RegularExpressions;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using DoHwa.Planet;

namespace DoHwa.UI
{
    public sealed class WelcomeHandlePanel : MonoBehaviour
    {
        [SerializeField] private TMP_InputField input;
        [SerializeField] private TMP_Text hint;
        [SerializeField] private Button confirm;
        [SerializeField] private CanvasGroup buttonVisual;
        [SerializeField] private GameObject form;
        [SerializeField] private GameObject arrival;
        [SerializeField] private TMP_Text arrivalTitle;
        private Action<string> completed;
        private string player;
        private bool saving;
        private const string Guide = "영문 소문자, 숫자, 밑줄로 3~24자";
        [Serializable] private class Request { public string value; public bool initial = true; }

        private void OnEnable()
        {
            KeyboardViewport.Changed += ApplyKeyboardInset;
            ApplyKeyboardInset();
        }
        private void OnDisable() => KeyboardViewport.Changed -= ApplyKeyboardInset;
        private void ApplyKeyboardInset() =>
            KeyboardViewport.SetBottom((RectTransform)transform, form.activeSelf ? KeyboardViewport.BottomFraction : 0f);

        private void Awake()
        {
            input.onValueChanged.AddListener(_ => Refresh());
            input.onSubmit.AddListener(_ => Submit());
            confirm.onClick.AddListener(Submit);
        }

        internal void Open(string playerId, Action<string> onComplete)
        {
            player = playerId;
            completed = onComplete;
            arrival.SetActive(false);
            form.SetActive(true);
            gameObject.SetActive(true);
            saving = false;
            input.SetTextWithoutNotify("");
            Refresh();
        }

        private string Handle => input.text.Trim().TrimStart('@').ToLowerInvariant();
        private bool Valid => Regex.IsMatch(Handle, @"\A[a-z0-9_]{3,24}\z") && !Handle.StartsWith("mote_", StringComparison.Ordinal);

        private void Refresh()
        {
            hint.text = Handle.StartsWith("mote_", StringComparison.Ordinal) ? "mote_로 시작하는 아이디는 사용할 수 없어요." : Guide;
            input.interactable = !saving;
            confirm.interactable = !saving && Valid;
            buttonVisual.alpha = confirm.interactable ? 1f : .55f;
        }

        private void ShowArrival(string handle)
        {
            input.DeactivateInputField();
            arrivalTitle.text = "@" + handle;
            form.SetActive(false);
            ApplyKeyboardInset();
            arrival.SetActive(true);
        }

        private async void Submit()
        {
            if (saving || !Valid || completed == null || player != PlanetApi.Player) return;
            saving = true;
            string handle = Handle;
            ShowArrival(handle);
            float shownAt = Time.realtimeSinceStartup;
            string savedHandle = null;
            string error = null;
            try
            {
                string result = await PlanetApi.Send("social/me", "PUT", JsonUtility.ToJson(new Request { value = handle }));
                var profile = JsonUtility.FromJson<SocialProfile>(result);
                if (profile?.playerId != player || string.IsNullOrEmpty(profile.handle))
                    throw new InvalidOperationException("저장 결과를 확인하지 못했어요. 다시 시도해 주세요.");
                savedHandle = profile.handle;
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }

            if (!this) return;
            while (Time.realtimeSinceStartup - shownAt < 2f)
            {
                await Awaitable.NextFrameAsync();
                if (!this) return;
            }
            if (player != PlanetApi.Player) return;
            if (error != null)
            {
                arrival.SetActive(false);
                form.SetActive(true);
                ApplyKeyboardInset();
                saving = false;
                Refresh();
                hint.text = error;
                return;
            }
            var next = completed;
            completed = null;
            next(savedHandle);
        }
    }
}
