using System.Globalization;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;

namespace Mote.UI
{
    public static class MoteLocalization
    {
        public const string Strings = "Mote UI";
        public const string Fonts = "Mote Fonts";

        private const string LanguagePreference = "Settings.Language";
        private const string DeviceLanguagePreference = "Settings.Language.Device";

        public static CultureInfo Culture => LocalizationSettings.SelectedLocale?.Identifier.CultureInfo
            ?? CultureInfo.InvariantCulture;

        public static string Get(string key, params object[] arguments) =>
            LocalizationSettings.StringDatabase.GetLocalizedString(Strings, key, arguments: arguments);

        internal static void SetLanguage(Locale locale)
        {
            PlayerPrefs.SetString(LanguagePreference, locale.Identifier.Code);
            PlayerPrefs.SetString(DeviceLanguagePreference, DeviceLanguageSignature());
            PlayerPrefs.Save();
            LocalizationSettings.SelectedLocale = locale;
        }

        private static string DeviceLanguageSignature()
        {
            string languageTag = CultureInfo.CurrentUICulture.Name;
#if UNITY_ANDROID && !UNITY_EDITOR
            using var localeClass = new AndroidJavaClass("java.util.Locale");
            using var deviceLocale = localeClass.CallStatic<AndroidJavaObject>("getDefault");
            languageTag = deviceLocale.Call<string>("toLanguageTag");
#elif UNITY_IOS && !UNITY_EDITOR
            languageTag = GetPreferredLanguage() ?? languageTag;
#endif
            return $"v2/{Application.systemLanguage}/{languageTag}";
        }

#if UNITY_IOS && !UNITY_EDITOR
        [System.Runtime.InteropServices.DllImport("__Internal", EntryPoint = "getPreferredLanguage")]
        private static extern string GetPreferredLanguage();
#endif

        private static bool MatchesLegacyDeviceLanguage(string savedDevice, ILocalesProvider locales)
        {
            if (savedDevice.StartsWith("v2/", System.StringComparison.Ordinal)) return false;
            string prefix = $"{Application.systemLanguage}/";
            if (savedDevice == prefix) return true;
            var supportedLocale = new SystemLocaleSelector().GetStartupLocale(locales);
            return savedDevice == prefix + supportedLocale?.Identifier.Code;
        }

        [System.Serializable]
        public sealed class SavedLanguageSelector : IStartupLocaleSelector
        {
            public Locale GetStartupLocale(ILocalesProvider locales)
            {
                string savedLanguage = PlayerPrefs.GetString(LanguagePreference);
                if (string.IsNullOrEmpty(savedLanguage)) return null;

                string currentDevice = DeviceLanguageSignature();
                string savedDevice = PlayerPrefs.GetString(DeviceLanguagePreference);
                if (savedDevice != currentDevice)
                {
                    if (!string.IsNullOrEmpty(savedDevice) && !MatchesLegacyDeviceLanguage(savedDevice, locales))
                    {
                        if (Application.isPlaying)
                        {
                            PlayerPrefs.DeleteKey(LanguagePreference);
                            PlayerPrefs.DeleteKey(DeviceLanguagePreference);
                            PlayerPrefs.Save();
                        }
                        return null;
                    }

                    if (Application.isPlaying)
                    {
                        PlayerPrefs.SetString(DeviceLanguagePreference, currentDevice);
                        PlayerPrefs.Save();
                    }
                }
                return locales.GetLocale(savedLanguage);
            }
        }
    }
}

