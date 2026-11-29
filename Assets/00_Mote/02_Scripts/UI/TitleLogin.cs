using System;
using System.Collections;
using TMPro;
using System.Threading.Tasks;
using Unity.Services.Authentication;
using Unity.Services.Core;
using UnityEngine;
using UnityEngine.UI;

namespace DoHwa.UI
{
    public sealed class TitleLogin : MonoBehaviour
    {
        [SerializeField] private TitleEntry entry;
        [SerializeField] private WelcomeHandlePanel welcome;
        [SerializeField] private ServerSettings serverSettings;
        [SerializeField] private CanvasGroup loginLogo;
        [SerializeField] private CanvasGroup mainCanvasGroup;
        [SerializeField] private Button googleButton;
        [SerializeField] private Button gamesButton;
        [SerializeField] private Button guestButton;
        [SerializeField] private TMP_Text progressLabel;
        [SerializeField] private CanvasGroup menuGroup;
        [SerializeField] private Animator buttonAnimator;
        private Coroutine dotAnimation;
        private bool pending;

        private const float LogoRevealStartAlpha = 0.70f;
        private void Awake() => menuGroup.alpha = 0f;

        [SerializeField] private SceneScreen screen;
        private void Start()
        {
            DoHwa.Planet.MobileDevicePush.RequestPermission();
            screen.Preparation = RestoreLogin();
        }

        private async Task RestoreLogin()
        {
            if (PlayerPrefs.GetString(AccountMenu.LastProviderKey) == AccountMenu.SignedOut)
            {
                await SetProgressAsync(false);
                return;
            }
            try
            {
                await SetProgressAsync(true);
                if (!this) return;
                await UnityServices.InitializeAsync();
                if (!this) return;
                var auth = AuthenticationService.Instance;
                var provider = PlayerPrefs.GetString(AccountMenu.LastProviderKey, "");
                bool legacy = string.IsNullOrEmpty(provider);
                if (legacy)
                {
                    // Older installations only recorded the SDK session, per profile.
                    SelectProfile("default");
                    bool external = auth.SessionTokenExists;
                    SelectProfile("guest");
                    bool guest = auth.SessionTokenExists;
                    if (guest == external) return;
                    provider = guest ? "Guest" : "External";
                }

                string profile = PlayerPrefs.GetString(AccountMenu.LastProfileKey, provider == "Guest" ? "guest" : "default");
                if (auth.Profile != profile) SelectProfile(profile);
                if (!auth.IsAuthorized)
                {
                    if (!auth.SessionTokenExists) return;
                    await auth.SignInAnonymouslyAsync(new SignInOptions { CreateAccount = false });
                }
                if (provider == "External")
                {
                    var info = await auth.GetPlayerInfoAsync();
                    bool hasGoogle = info.Identities.Exists(i => i.TypeId == serverSettings.GoogleProvider);
                    bool hasGames = info.Identities.Exists(i => i.TypeId == "google-play-games");
                    if (hasGoogle == hasGames) return;
                    provider = hasGoogle ? "Google" : "GPGS";
                }
                if (this) await ShowEntryAsync(provider);
            }
            catch (Exception ex)
            {
                if (this) SystemUI.ShowNotice("로그인 실패", "로그인을 완료하지 못했어요. 다시 시도해 주세요.");
                Debug.LogWarning($"Login restore failed: {ex.GetType().Name}");
            }
            finally
            {
                if (this && gameObject.activeSelf && !welcome.gameObject.activeSelf) await SetProgressAsync(false);
            }
        }

        private async Task SetProgressAsync(bool loading)
        {
            pending = true;
            AllowMenuInput(false);
            await FadeTo(0f, 0.12f);
            if (!this) return;
            if (!loading)
            {
                while (mainCanvasGroup.alpha < LogoRevealStartAlpha)
                {
                    await Awaitable.NextFrameAsync();
                    if (!this) return;
                }
            }
            loginLogo.alpha = menuGroup.alpha;
            loginLogo.gameObject.SetActive(!loading);
            googleButton.gameObject.SetActive(!loading);
            gamesButton.gameObject.SetActive(!loading);
            guestButton.gameObject.SetActive(!loading);
            if (!loading) buttonAnimator.Play("LoginButtons", 0, 0f);
            if (dotAnimation != null)
            {
                StopCoroutine(dotAnimation);
                dotAnimation = null;
            }
            progressLabel.gameObject.SetActive(loading);
            if (loading)
            {
                const string message = "로그인 중";
                progressLabel.text = message + "...";
                dotAnimation = StartCoroutine(AnimateDots(message.Length));
            }
            await FadeTo(1f, 0.20f);
            if (!this) return;
            pending = loading;
            AllowMenuInput(!loading);
        }

        private async Task FadeTo(float target, float duration)
        {
            float from = menuGroup.alpha;
            if (Mathf.Approximately(from, target)) return;
            float elapsed = 0f;
            while (elapsed < duration)
            {
                await Awaitable.NextFrameAsync();
                if (!this) return;
                elapsed += Time.unscaledDeltaTime;
                loginLogo.alpha = menuGroup.alpha = Mathf.SmoothStep(from, target, elapsed / duration);
            }
        }

        private void AllowMenuInput(bool allowed)
        {
            loginLogo.blocksRaycasts = allowed;
            menuGroup.interactable = allowed;
            menuGroup.blocksRaycasts = allowed;
        }

        private IEnumerator AnimateDots(int labelLength)
        {
            var delay = new WaitForSecondsRealtime(0.32f);
            int dots = 1;
            while (true)
            {
                progressLabel.maxVisibleCharacters = labelLength + dots;
                yield return delay;
                dots = dots % 3 + 1;
            }
        }


        private async Task ShowEntryAsync(string provider)
        {
            var endpoint = serverSettings.Endpoint;
            var auth = AuthenticationService.Instance;
            using var request = new UnityEngine.Networking.UnityWebRequest(new Uri(endpoint, "/api/auth/login"), "POST");
            request.downloadHandler = new UnityEngine.Networking.DownloadHandlerBuffer();
            request.SetRequestHeader("Authorization", "Bearer " + auth.AccessToken);
            request.timeout = 15;
            request.redirectLimit = 0;
            try { await request.SendWebRequest(); }
            catch (Exception) when (request.responseCode == 410)
            {
                auth.SignOut(true);
                DoHwa.Planet.PlanetApi.SetLogin(null);
                PlayerPrefs.DeleteKey(AccountMenu.LastProfileKey);
                PlayerPrefs.SetString(AccountMenu.LastProviderKey, AccountMenu.SignedOut);
                PlayerPrefs.Save();
                if (this) SystemUI.ShowNotice("회원 탈퇴", "탈퇴가 완료된 계정이에요.");
                return;
            }
            if (!this) return;
            var response = JsonUtility.FromJson<DoHwa.Planet.PlanetApi.LoginProfile>(request.downloadHandler.text);
            if (response == null || response.playerId != auth.PlayerId)
                throw new InvalidOperationException("Unexpected player in server login response.");
            DoHwa.Planet.PlanetApi.Endpoint = endpoint;
            DoHwa.Planet.PlanetApi.SetLogin(response);
            await DoHwa.Planet.PlanetApi.Read(response.playerId);
            if (!this || DoHwa.Planet.PlanetApi.Player != response.playerId) return;
            AccountMenu.RememberLogin(provider, auth.Profile);
            DoHwa.Planet.MobileDevicePush.Login(response.playerId);
            await FadeTo(0f, 0.14f);
            if (!this) return;
            progressLabel.gameObject.SetActive(false);
            if (response.needsHandle)
            {
                welcome.Open(response.playerId, handle =>
                {
                    response.handle = handle;
                    response.needsHandle = false;
                    FinishWelcome();
                });
                return;
            }
            await ShowPlanetEntry();
        }

        private async void FinishWelcome()
        {
            welcome.GetComponent<Animation>().Play("WelcomeOut");
            await ShowPlanetEntry();
            if (welcome) welcome.gameObject.SetActive(false);
        }

        private async Task ShowPlanetEntry()
        {
            entry.Show();
            buttonAnimator.Play("EntryButtons", 0, 0f);
            await FadeTo(1f, 0.24f);
            if (!this) return;
            AllowMenuInput(true);
            gameObject.SetActive(false);
        }

        public void GuestLogin()
        {
            if (pending || SystemUI.PopupCapturesInput) return;
            SystemUI.Confirm("게스트 로그인", "앱을 삭제하거나 기기를 바꾸면\n게스트 데이터를 복구할 수 없어요.",
                "계속하기", () => SignIn("Guest", SignInGuest));
        }

        public void GoogleLogin()
        {
            if (pending || SystemUI.PopupCapturesInput) return;
#if UNITY_EDITOR || UNITY_STANDALONE || UNITY_ANDROID
            SignIn("Google", async () =>
            {
                string token = await GoogleCredentials.Google(serverSettings, destroyCancellationToken);
                SelectProfile("default");
                await AuthenticationService.Instance.SignInWithOpenIdConnectAsync(serverSettings.GoogleProvider, token);
            });
#else
            ShowAndroidNotice();
#endif
        }

        public void PlayGamesLogin()
        {
            if (pending || SystemUI.PopupCapturesInput) return;
#if UNITY_ANDROID && !UNITY_EDITOR
            SignIn("GPGS", async () =>
            {
                string code = await GoogleCredentials.PlayGames();
                SelectProfile("default");
                await AuthenticationService.Instance.SignInWithGooglePlayGamesAsync(code);
            });
#else
            ShowAndroidNotice();
#endif
        }

        private static void ShowAndroidNotice() =>
            SystemUI.ShowNotice("로그인", "Android 기기에서 로그인할 수 있어요.");

        private static async Task SignInGuest()
        {
            var auth = AuthenticationService.Instance;
            if (auth.Profile == "guest" && auth.IsAuthorized) return;
            SelectProfile("guest");
            await auth.SignInAnonymouslyAsync();
        }

        private static void SelectProfile(string profile)
        {
            var auth = AuthenticationService.Instance;
            if (auth.IsSignedIn) auth.SignOut();
            if (auth.Profile != profile) auth.SwitchProfile(profile);
        }

        private async void SignIn(string provider, Func<Task> authenticate)
        {
            if (pending) return;
            try
            {
                await SetProgressAsync(true);
                if (!this) return;
                await UnityServices.InitializeAsync();
                await authenticate();
                if (!this) return;
                await ShowEntryAsync(provider);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!this) return;
                Debug.LogWarning($"Login failed ({provider}): {ex.GetType().Name}");
                SystemUI.ShowNotice("로그인 실패", "로그인을 완료하지 못했어요. 다시 시도해 주세요.");
            }
            finally
            {
                if (this && gameObject.activeSelf && !welcome.gameObject.activeSelf) await SetProgressAsync(false);
            }
        }


    }
}
