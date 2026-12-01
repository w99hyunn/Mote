using System;
using System.Threading.Tasks;
using Unity.Services.Authentication;
using Unity.Services.Core;
using UnityEngine;
using UnityEngine.UI;

namespace Mote.UI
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
        [SerializeField] private Animator skyFlight;
        [SerializeField] private LoginPassage passage;
        [SerializeField] private CanvasGroup menuGroup;
        [SerializeField] private Animator buttonAnimator;
        private static readonly int Departure = Animator.StringToHash("Base Layer.Departure");
        private static readonly int Rest = Animator.StringToHash("Base Layer.Rest");
        private bool pending;
        private int fadeVersion;

        private const float LogoRevealStartAlpha = 0.70f;
        [SerializeField] private Animator backgroundReveal;
        [SerializeField] private Animator interfaceReveal;
        private Task firstReveal;
        private bool waitingForPassage;
        private Animation welcomeAnimation;

        private void Awake()
        {
            welcome.TryGetComponent<Animation>(out var animation);
            welcomeAnimation = animation;
            menuGroup.alpha = loginLogo.alpha = 0f;
            backgroundReveal.speed = interfaceReveal.speed = 0f;
        }

        private async Task RevealMainAsync()
        {
            await GameSupport.WaitUntilLoadedAsync();
            if (!this) return;
            await Awaitable.EndOfFrameAsync(destroyCancellationToken);
            do
            {
                await Awaitable.NextFrameAsync(destroyCancellationToken);
                // Preserve intermediate poses when a cold-start frame stalls.
                float rate = Mathf.Min(1f, (1f / 30f) / Mathf.Max(.0001f, Time.unscaledDeltaTime));
                backgroundReveal.speed = interfaceReveal.speed = rate;
            }
            while (backgroundReveal.GetCurrentAnimatorStateInfo(0).normalizedTime < 1f ||
                   interfaceReveal.GetCurrentAnimatorStateInfo(0).normalizedTime < 1f);

            backgroundReveal.speed = interfaceReveal.speed = 1f;
            if (waitingForPassage) StartPassage();
            Mote.Planet.MobileDevicePush.RequestPermission();
        }

        [SerializeField] private SceneScreen screen;
        private void Start()
        {
            firstReveal = RevealMainAsync();
            screen.Preparation = RestoreLogin();
        }

        private async Task RestoreLogin()
        {
            if (PlayerPrefs.GetString(AccountMenu.LastProviderKey) == AccountMenu.SignedOut)
            {
                await ShowLoginOptions();
                return;
            }
            try
            {
                BeginLogin();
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
                    var options = new SignInOptions { CreateAccount = false };
                    try
                    {
                        await auth.SignInAnonymouslyAsync(options);
                    }
                    catch (RequestFailedException error) when (error.ErrorCode is CommonErrorCodes.Unknown
                        or CommonErrorCodes.ServiceUnavailable or CommonErrorCodes.Timeout or CommonErrorCodes.TransportError)
                    {
                        if (!this) return;
                        await Task.Delay(1000, destroyCancellationToken);
                        if (!this || auth.Profile != profile || !auth.SessionTokenExists) return;
                        if (!auth.IsAuthorized) await auth.SignInAnonymouslyAsync(options);
                    }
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
            catch (OperationCanceledException) when (!this) { }
            catch (Exception ex)
            {
                if (this) SystemUI.ShowNotice("로그인 실패", "로그인을 완료하지 못했어요. 다시 시도해 주세요.");
                Debug.LogWarning($"Login restore failed: {ex.GetType().Name}");
            }
            finally
            {
                if (this && gameObject.activeSelf && !welcome.gameObject.activeSelf) await ShowLoginOptions();
            }
        }

        private void BeginLogin()
        {
            pending = true;
            AllowMenuInput(false);
            if (firstReveal != null && !firstReveal.IsCompleted)
                waitingForPassage = true;
            else
                StartPassage();
        }

        private void StartPassage()
        {
            waitingForPassage = false;
            passage.Depart();
            skyFlight.CrossFadeInFixedTime(Departure, .06f);
            _ = FadeTo(0f, .12f);
        }

        private void SetLoginOptionsVisible(bool visible)
        {
            loginLogo.gameObject.SetActive(visible);
            googleButton.gameObject.SetActive(visible);
            gamesButton.gameObject.SetActive(visible);
            guestButton.gameObject.SetActive(visible);
        }

        private async Task ShowLoginOptions()
        {
            waitingForPassage = false;
            pending = true;
            AllowMenuInput(false);
            passage.Reveal();
            skyFlight.CrossFadeInFixedTime(Rest, .28f);
            while (mainCanvasGroup.alpha < LogoRevealStartAlpha)
            {
                await Awaitable.NextFrameAsync();
                if (!this) return;
            }
            SetLoginOptionsVisible(true);
            buttonAnimator.Play("LoginButtons", 0, 0f);
            await FadeTo(1f, .20f);
            if (!this) return;
            pending = false;
            AllowMenuInput(true);
        }

        private async Task FadeTo(float target, float duration)
        {
            int version = ++fadeVersion;
            float from = menuGroup.alpha;
            if (Mathf.Approximately(from, target)) return;
            float elapsed = 0f;
            while (elapsed < duration)
            {
                await Awaitable.NextFrameAsync();
                if (!this || version != fadeVersion) return;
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
            catch (Exception) when (request.result != UnityEngine.Networking.UnityWebRequest.Result.Success) { }
            if (request.responseCode == 410)
            {
                auth.SignOut(true);
                Mote.Planet.PlanetApi.SetLogin(null);
                PlayerPrefs.DeleteKey(AccountMenu.LastProfileKey);
                PlayerPrefs.SetString(AccountMenu.LastProviderKey, AccountMenu.SignedOut);
                PlayerPrefs.Save();
                if (this) SystemUI.ShowNotice("회원 탈퇴", "탈퇴가 완료된 계정이에요.");
                return;
            }
            if (!this) return;
            if (request.result != UnityEngine.Networking.UnityWebRequest.Result.Success)
            {
                Debug.LogWarning($"Mote login request failed: HTTP {request.responseCode} ({request.result})");
                throw new InvalidOperationException("로그인 서버 요청에 실패했어요.");
            }
            var response = JsonUtility.FromJson<Mote.Planet.PlanetApi.LoginProfile>(request.downloadHandler.text);
            if (response == null || response.playerId != auth.PlayerId)
                throw new InvalidOperationException("Unexpected player in server login response.");
            Mote.Planet.PlanetApi.Endpoint = endpoint;
            Mote.Planet.PlanetApi.SetLogin(response);
            await Mote.Planet.PlanetApi.Read(response.playerId);
            if (!this || Mote.Planet.PlanetApi.Player != response.playerId) return;
            AccountMenu.RememberLogin(provider, auth.Profile);
            Mote.Planet.MobileDevicePush.Login(response.playerId);
            await firstReveal;
            if (!this) return;
            await passage.CoverForArrival();
            if (!this) return;
            ++fadeVersion;
            welcome.TryGetComponent<Animation>(out var animation);
            welcomeAnimation = animation;
            menuGroup.alpha = loginLogo.alpha = 0f;
            SetLoginOptionsVisible(false);
            passage.Reveal();
            skyFlight.CrossFadeInFixedTime(Rest, .28f);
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
            welcomeAnimation.Play("WelcomeOut");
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
                BeginLogin();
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
                if (this && gameObject.activeSelf && !welcome.gameObject.activeSelf) await ShowLoginOptions();
            }
        }


    }
}
