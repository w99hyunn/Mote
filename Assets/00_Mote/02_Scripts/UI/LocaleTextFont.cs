using TMPro;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;
using UnityEngine.ResourceManagement.AsyncOperations;

namespace Mote.UI
{
    [RequireComponent(typeof(TMP_Text))]
    public sealed class LocaleTextFont : MonoBehaviour
    {
        [SerializeField] private TMP_Text label;
        [SerializeField] private bool multilingualContent;
        private TMP_FontAsset originalFont;
        private Material originalMaterial;
        private Locale selectedLocale;
        private string observedText;
        private string requestedFontCode;
        private AsyncOperationHandle<TMP_FontAsset> pendingFont;
        private AsyncOperationHandle<TMP_FontAsset> appliedFont;
        private bool waitingToShow;

        private void Awake()
        {
            originalFont = label.font;
            originalMaterial = label.fontSharedMaterial;
        }

        private void OnEnable()
        {
            label.RegisterDirtyVerticesCallback(OnTextChanged);
            LocalizationSettings.SelectedLocaleChanged += Apply;
            Apply(LocalizationSettings.SelectedLocale);
        }

        private void OnDisable()
        {
            label.UnregisterDirtyVerticesCallback(OnTextChanged);
            LocalizationSettings.SelectedLocaleChanged -= Apply;
            requestedFontCode = null;
            CancelPendingFont();
            ApplyFont(originalFont, originalMaterial);
        }

        private void Apply(Locale locale)
        {
            selectedLocale = locale;
            observedText = label.text;
            RefreshFont();
        }

        private void OnTextChanged()
        {
            string text = label.text;
            if (observedText == text) return;
            observedText = text;
            RefreshFont();
        }

        private void RefreshFont()
        {
            Locale fontLocale = null;
            if (!originalFont.HasCharacters(observedText))
            {
                fontLocale = selectedLocale;
                if (multilingualContent)
                {
                    string messageLocale = ResolveMessageLocale(observedText, selectedLocale?.Identifier.Code);
                    if (!string.IsNullOrEmpty(messageLocale))
                        fontLocale = LocalizationSettings.AvailableLocales.GetLocale(messageLocale) ?? selectedLocale;
                }
            }
            string code = fontLocale?.Identifier.Code ?? string.Empty;
            if (requestedFontCode == code) return;
            requestedFontCode = code;

            CancelPendingFont();
            if (code.Length == 0)
            {
                ApplyFont(originalFont, originalMaterial);
                return;
            }

            pendingFont = LocalizationSettings.AssetDatabase
                .GetLocalizedAssetAsync<TMP_FontAsset>(MoteLocalization.Fonts, "UI", fontLocale);
            // Localization releases its table assets on locale changes, even while TMP still uses them.
            Addressables.ResourceManager.Acquire(pendingFont);
            if (pendingFont.IsDone)
            {
                OnFontLoaded(pendingFont);
                return;
            }
            if (label.enabled)
            {
                waitingToShow = true;
                label.enabled = false;
            }
            pendingFont.Completed += OnFontLoaded;
        }

        private void CancelPendingFont()
        {
            if (!pendingFont.IsValid()) return;
            pendingFont.Completed -= OnFontLoaded;
            Addressables.Release(pendingFont);
            pendingFont = default;
        }

        private void OnFontLoaded(AsyncOperationHandle<TMP_FontAsset> load)
        {
            pendingFont = default;
            string code = requestedFontCode;
            OnTextChanged();
            if (requestedFontCode != code)
            {
                Addressables.Release(load);
                return;
            }
            if (load.Status == AsyncOperationStatus.Succeeded && load.Result)
            {
                var font = load.Result;
                var defaultFont = TMP_Settings.defaultFontAsset;
                // Reuse the built-in Hangul atlas without copying it into each locale bundle.
                if (defaultFont && defaultFont != font && !font.fallbackFontAssetTable.Contains(defaultFont))
                {
                    font.fallbackFontAssetTable.Insert(0, defaultFont);
#if UNITY_EDITOR
                    // Asset Database play mode shares the imported font with the editor.
                    void RestoreFallbacks(UnityEditor.PlayModeStateChange state)
                    {
                        if (state != UnityEditor.PlayModeStateChange.ExitingPlayMode) return;
                        UnityEditor.EditorApplication.playModeStateChanged -= RestoreFallbacks;
                        if (font) font.fallbackFontAssetTable.Remove(defaultFont);
                    }
                    UnityEditor.EditorApplication.playModeStateChanged += RestoreFallbacks;
#endif
                }
                ApplyFont(font, font.material);
                appliedFont = load;
            }
            else
            {
                if (load.Status != AsyncOperationStatus.Succeeded) requestedFontCode = null;
                Addressables.Release(load);
                ApplyFont(originalFont, originalMaterial);
            }
        }

        private void ApplyFont(TMP_FontAsset font, Material material)
        {
            label.font = font;
            label.fontSharedMaterial = material;
            if (waitingToShow)
            {
                waitingToShow = false;
                label.enabled = true;
            }
            if (!appliedFont.IsValid()) return;
            Addressables.Release(appliedFont);
            appliedFont = default;
        }

        private static string ResolveMessageLocale(string text, string selectedLocale)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;

            bool hasHan = false;
            bool hasBopomofo = false;
            bool hasFullwidth = false;
            int simplified = 0;
            int traditional = 0;
            for (int i = 0; i < text.Length; i++)
            {
                int scalar = text[i];
                if (char.IsSurrogatePair(text, i))
                {
                    scalar = char.ConvertToUtf32(text, i);
                    i++;
                }

                // Kana and Bopomofo distinguish writing systems that share Han characters.
                if (scalar is (>= 0x3041 and <= 0x309F) or (>= 0x30A1 and <= 0x30FF)
                    or (>= 0x31F0 and <= 0x31FF) or (>= 0xFF66 and <= 0xFF9F)
                    or (>= 0x1B000 and <= 0x1B16F))
                    return "ja";
                if (scalar is (>= 0x3105 and <= 0x312F) or (>= 0x31A0 and <= 0x31BF))
                    hasBopomofo = true;
                if (scalar is (>= 0x3000 and <= 0x303F) or (>= 0xFF01 and <= 0xFF5E))
                    hasFullwidth = true;
                if (scalar is not ((>= 0x3400 and <= 0x4DBF) or (>= 0x4E00 and <= 0x9FFF)
                    or (>= 0xF900 and <= 0xFAFF) or (>= 0x20000 and <= 0x2FA1F)
                    or (>= 0x30000 and <= 0x3347F)))
                    continue;

                hasHan = true;
                if (HanScriptVariants.Simplified.Contains(scalar)) simplified++;
                if (HanScriptVariants.Traditional.Contains(scalar)) traditional++;
            }

            if (hasBopomofo) return "zh-Hant";
            if (!hasHan && !hasFullwidth) return string.Empty;
            if (simplified != traditional) return simplified > traditional ? "zh-Hans" : "zh-Hant";
            return selectedLocale is "ja" or "zh-Hans" or "zh-Hant" ? selectedLocale : "zh-Hans";
        }
    }
}

