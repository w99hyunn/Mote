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
        [SerializeField] private GameObject publisherCredit;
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

        private Animation welcomeAnimation;

        private void Awake()
        {
            welcome.TryGetComponent<Animation>(out var animation);
            welcomeAnimation = animation;
            menuGroup.alpha = loginLogo.alpha = 0f;
            AllowMenuInput(false);
        }

        [SerializeField] private SceneScreen screen;
        private void Start()
        {
            screen.Preparation = RestoreLogin();
        }

        private async Task RestoreLogin()
        {
            bool fromSplash = !SystemUI.IsSceneTransitionVisible;
            try
            {
                if (fromSplash)
                {
                    SetLoginButtonsVisible(false);
                    menuGroup.alpha = loginLogo.alpha = 1f;
                }

                await GameSupport.WaitUntilLoadedAsync();
                if (!this) return;
                Mote.Planet.MobileDevicePush.RequestPermission();
                if (PlayerPrefs.GetString(AccountMenu.LastProviderKey) == AccountMenu.SignedOut) return;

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
                if (!auth.IsAuthorized && !auth.SessionTokenExists) return;
                if (fromSplash)
                {
                    publisherCredit.SetActive(true);
                    await PresentLaunchLogo();
                    BeginLogin(keepLogo: true);
                }
                if (!auth.IsAuthorized)
                {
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
                if (this) await ShowEntryAsync(provider, enterOnRestore: fromSplash);
            }
            catch (OperationCanceledException) when (!this) { }
            catch (Exception ex)
            {
                if (this) SystemUI.ShowNotice(MoteLocalization.Get("SignInFailed"), MoteLocalization.Get("SignInRetry"));
                Debug.LogWarning($"Login restore failed: {ex.GetType().Name}");
            }
            finally
            {
                if (this && gameObject.activeSelf && !welcome.gameObject.activeSelf)
                {
                    if (fromSplash && pending) await passage.CoverForArrival();
                    if (this) await ShowLoginOptions();
                }
            }
        }

        private async Awaitable PresentLaunchLogo()
        {
            const float displaySeconds = .5f;
            var token = destroyCancellationToken;
            // Start counting after the loaded scene has drawn its first foreground frame.
            double lastRenderedAt = -1d;
            double visibleSeconds = 0d;
            while (visibleSeconds < displaySeconds)
            {
                await Awaitable.EndOfFrameAsync(token);
                if (!Application.isEditor && !Application.isFocused)
                    lastRenderedAt = -1d;
                else if (UnityEngine.Rendering.OnDemandRendering.willCurrentFrameRender)
                {
                    double now = Time.unscaledTimeAsDouble;
                    if (lastRenderedAt >= 0d) visibleSeconds += Math.Min(now - lastRenderedAt, .1d);
                    lastRenderedAt = now;
                }
                await Awaitable.NextFrameAsync(token);
            }
        }

        private void BeginLogin(bool keepLogo = false)
        {
            pending = true;
            AllowMenuInput(false);
            passage.Depart();
            skyFlight.CrossFadeInFixedTime(Departure, .06f);
            if (!keepLogo) _ = FadeTo(0f, .12f);
        }

        private void SetLoginButtonsVisible(bool visible)
        {
            googleButton.gameObject.SetActive(visible);
            gamesButton.gameObject.SetActive(visible);
            guestButton.gameObject.SetActive(visible);
        }

        private async Task ShowLoginOptions()
        {
            pending = true;
            AllowMenuInput(false);
            passage.Reveal();
            skyFlight.CrossFadeInFixedTime(Rest, .28f);
            publisherCredit.SetActive(false);
            loginLogo.gameObject.SetActive(true);
            SetLoginButtonsVisible(true);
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

        private async Task ShowEntryAsync(string provider, bool enterOnRestore = false)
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
                try { await Mote.Planet.ChatHistoryCache.EraseAccount(auth.PlayerId, endpoint); }
                catch (System.IO.IOException e) { Debug.LogWarning(e.GetType().Name); }
                await Mote.Planet.MobileDevicePush.Logout(true);
                auth.SignOut(true);
                Mote.Planet.PlanetApi.SetLogin(null);
                PlayerPrefs.DeleteKey(AccountMenu.LastProfileKey);
                PlayerPrefs.SetString(AccountMenu.LastProviderKey, AccountMenu.SignedOut);
                PlayerPrefs.Save();
                if (this) SystemUI.ShowNotice(MoteLocalization.Get("DeleteAccount"), MoteLocalization.Get("DeletedAccount"));
                return;
            }
            if (!this) return;
            if (request.result != UnityEngine.Networking.UnityWebRequest.Result.Success)
            {
                Debug.LogWarning($"Mote login request failed: HTTP {request.responseCode} ({request.result})");
                throw new InvalidOperationException(MoteLocalization.Get("SignInServerFailed"));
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
            await passage.CoverForArrival();
            if (!this) return;
            if (enterOnRestore && !response.needsHandle)
            {
                await SystemUI.LoadSceneAsync("InGame", passage);
                return;
            }
            ++fadeVersion;
            menuGroup.alpha = loginLogo.alpha = 0f;
            publisherCredit.SetActive(false);
            loginLogo.gameObject.SetActive(false);
            SetLoginButtonsVisible(false);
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
            SystemUI.Confirm(MoteLocalization.Get("GuestTitle"), MoteLocalization.Get("GuestWarning"),
                MoteLocalization.Get("Continue"), () => SignIn("Guest", SignInGuest));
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
            SystemUI.ShowNotice(MoteLocalization.Get("SignIn"), MoteLocalization.Get("AndroidSignIn"));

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
                SystemUI.ShowNotice(MoteLocalization.Get("SignInFailed"), MoteLocalization.Get("SignInRetry"));
            }
            finally
            {
                if (this && gameObject.activeSelf && !welcome.gameObject.activeSelf) await ShowLoginOptions();
            }
        }


    }
}
