using Mote.UI;
using Unity.Services.LevelPlay;
using UnityEngine;
using UnityEngine.UI;

namespace Mote.Planet
{
    public sealed class PlanetBanner : MonoBehaviour
    {
        [SerializeField] private LevelPlayBannerAdBehaviour banner;
        [SerializeField] private Image surface;
        [SerializeField] private LayoutElement reservedSpace;
        [SerializeField] private PlanetMenu menu;

        private static volatile bool sdkReady;
        private const string ConsentKey = "Mote.Ads.Personalization.V1";
        private const string LegacyConsentKey = "Mote.Ads.Consent.V1";
        private static bool initializing;
        private static float nextInitialization;
        private static bool PersonalizedAds => PlayerPrefs.GetInt(ConsentKey, 1) == 1;
        internal static bool ShouldShowBanner => Application.platform == RuntimePlatform.Android &&
            PlanetApi.AdFreeUntil <= Time.realtimeSinceStartupAsDouble;
        private Canvas slotCanvas;
        private float density = 1f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ObserveInitialization()
        {
            // Keep explicit opt-outs. The old display preference cannot grant personalization consent.
            if (!PlayerPrefs.HasKey(ConsentKey) && PlayerPrefs.GetInt(LegacyConsentKey, 1) == 0)
            {
                PlayerPrefs.SetInt(ConsentKey, 0);
                PlayerPrefs.Save();
            }
            sdkReady = false;
            initializing = false;
            nextInitialization = 0;
            LevelPlay.OnInitSuccess -= OnInitialized;
            LevelPlay.OnInitSuccess += OnInitialized;
            LevelPlay.OnInitFailed -= InitializationFailed;
            LevelPlay.OnInitFailed += InitializationFailed;
        }

        private static void OnInitialized(LevelPlayConfiguration configuration) { initializing = false; sdkReady = true; }
        private static void InitializationFailed(LevelPlayInitError error) { initializing = false; nextInitialization = Time.unscaledTime + 30f; }

        internal static void ChangeConsent()
        {
            bool allow = !PersonalizedAds;
            string title = MoteLocalization.Get("AdsPrivacy");
            SystemUI.Confirm(title, MoteLocalization.Get(allow ? "AdsConsentQuestion" : "AdsRevokeQuestion"),
                MoteLocalization.Get(allow ? "AllowAds" : "DisableAds"), () =>
                {
                    PlayerPrefs.SetInt(ConsentKey, allow ? 1 : 0);
                    PlayerPrefs.Save();
                    if (sdkReady || initializing) ApplyPrivacy(allow);
                });
        }

        private static void ApplyPrivacy(bool consent)
        {
            // Leave consent to the SDK's consent provider until the player makes a choice.
            if (PlayerPrefs.HasKey(ConsentKey)) LevelPlayPrivacySettings.SetGDPRConsent(consent);
            LevelPlayPrivacySettings.SetCCPA(true);
        }
        private Rect safeArea;
        private Vector2Int resolution;
        private bool fits, requested, loaded, shown, paused;
        private float retryAt;
        private float bottomPadding;
        private bool lastConsent, adSlotVisible;

        private void Awake()
        {
            slotCanvas = surface.GetComponentInParent<Canvas>(true);
            bottomPadding = surface.rectTransform.offsetMin.y;
#if UNITY_ANDROID && !UNITY_EDITOR
            using var resources = UnityEngine.Android.AndroidApplication.currentActivity.Call<AndroidJavaObject>("getResources");
            using var metrics = resources.Call<AndroidJavaObject>("getDisplayMetrics");
            density = metrics.Get<float>("density");
#else
            enabled = false;
#endif
        }

        private void OnEnable()
        {
            banner.OnAdLoaded.AddListener(OnLoaded);
            banner.OnAdLoadFailed.AddListener(OnLoadFailed);
            resolution = default;
        }

        private void OnDisable()
        {
            banner.OnAdLoaded.RemoveListener(OnLoaded);
            banner.OnAdLoadFailed.RemoveListener(OnLoadFailed);
            banner.DestroyAd();
            requested = loaded = shown = false;
        }

        private void OnApplicationPause(bool value)
        {
            paused = value;
            if (value && shown) SetShown(false);
        }

        private void LateUpdate()
        {
            bool slot = ShouldShowBanner;
            if (slot != adSlotVisible)
            {
                adSlotVisible = slot;
                menu.SetBannerVisible(slot);
            }
            bool consent = PersonalizedAds;
            if (consent != lastConsent || !slot)
            {
                lastConsent = consent;
                if (requested)
                {
                    banner.DestroyAd();
                    requested = loaded = shown = false;
                }
                if (!slot) return;
            }
            if (!sdkReady && !initializing && Time.unscaledTime >= nextInitialization)
            {
                var settings = Resources.Load<LevelPlayMediationSettings>("LevelPlayMediationSettings");
                if (settings && !string.IsNullOrWhiteSpace(settings.AndroidAppKey))
                {
                    initializing = true;
                    ApplyPrivacy(consent);
                    LevelPlay.Init(settings.AndroidAppKey);
                }
                else nextInitialization = Time.unscaledTime + 30f;
            }
            var size = new Vector2Int(Screen.width, Screen.height);
            if (resolution != size || safeArea != Screen.safeArea)
            {
                resolution = size;
                safeArea = Screen.safeArea;
                UpdatePlacement();
            }

            bool visible = fits && !paused && surface.isActiveAndEnabled && slotCanvas.isActiveAndEnabled && slotCanvas.rootCanvas.isActiveAndEnabled &&
                !SystemUI.PopupCapturesInput && !SystemUI.IsSceneTransitionVisible;
            if (!requested && visible && Time.unscaledTime >= retryAt && sdkReady)
            {
                requested = true;
                banner.LoadAd();
            }
            if (loaded && visible != shown) SetShown(visible);
        }

        private void UpdatePlacement()
        {
            Canvas.ForceUpdateCanvases();
            var slot = surface.rectTransform;
            float scale = slotCanvas.scaleFactor;
            float unitsPerDp = density / scale;
            float bottomInset = bottomPadding + 10f * unitsPerDp;
            float availableWidth = ((RectTransform)slot.parent).rect.width;
            float adWidth = 320f * unitsPerDp;
            float halfFreeWidth = Mathf.Max(0f, (availableWidth - adWidth) * 0.5f);
            float dockPadding = Mathf.Min(halfFreeWidth, 5f * unitsPerDp);
            float dockHeight = 50f * unitsPerDp + dockPadding * 2f;
            float padding = Mathf.Min(halfFreeWidth, 7f * unitsPerDp);
            float width = Mathf.Min(availableWidth, adWidth + padding * 2f);
            float height = 50f * unitsPerDp + padding * 2f;
            slot.sizeDelta = new Vector2(width - availableWidth, height);
            slot.anchoredPosition = new Vector2(slot.anchoredPosition.x, bottomInset + dockHeight * 0.5f + 4f * unitsPerDp + height * (slot.pivot.y - 0.5f));
            reservedSpace.preferredHeight = bottomInset + dockHeight;
            menu.ApplyBottomInset();
            fits = slot.rect.width * scale >= 320f * density;
            var center = RectTransformUtility.WorldToScreenPoint(null, slot.TransformPoint(slot.rect.center));
            // LevelPlay 9.7.1 Android writes custom offsets directly to FrameLayout pixel margins.
            var position = new Vector2(Mathf.Round(center.x - 160f * density),
                Mathf.Round(Screen.height - center.y - 25f * density));
            if (position == banner.CustomPosition) return;
            banner.DestroyAd();
            requested = loaded = shown = false;
            banner.CustomPosition = position;
        }

        private void OnLoaded(LevelPlayAdInfo info) => loaded = true;

        private void OnLoadFailed(LevelPlayAdError error)
        {
            requested = loaded = shown = false;
            retryAt = Time.unscaledTime + 30f;
        }

        private void SetShown(bool visible)
        {
            shown = visible;
            if (visible) banner.ShowAd();
            else banner.HideAd();
        }
    }
}
