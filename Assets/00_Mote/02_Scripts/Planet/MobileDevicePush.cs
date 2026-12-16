using System;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;
#if UNITY_ANDROID
using UnityEngine.Android;
using UnityEngine.Scripting;
#elif UNITY_IOS
using System.Runtime.InteropServices;
#endif

namespace Mote.Planet
{
    internal static class MobileDevicePush
    {
        [Serializable] internal sealed class Tap
        {
            public string player, kind, peer, seq;
            internal long Sequence => long.TryParse(seq, out var n) && n > 0 && n < long.MaxValue ? n : 0;
        }

#if UNITY_IOS && !UNITY_EDITOR
        [DllImport("__Internal")] private static extern string MoteAppleTakePushTap();
#endif
        internal static Tap TakeTap(string player)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            using var activity = new AndroidJavaClass("com.openframe.mote.MoteGameActivity");
            return ParseTap(activity.CallStatic<string>("takePushTap"), player);
#elif UNITY_IOS && !UNITY_EDITOR
            return ParseTap(MoteAppleTakePushTap(), player);
#else
            return null;
#endif
        }

        internal static Tap ParseTap(string json, string player)
        {
            if (string.IsNullOrEmpty(player) || string.IsNullOrEmpty(json) || json.Length > 1024) return null;
            try
            {
                var tap = JsonUtility.FromJson<Tap>(json);
                return tap?.player == player && tap.kind is "message" or "note" or "request" ? tap : null;
            }
            catch (ArgumentException) { return null; }
        }

        internal static int Options => PlayerPrefs.GetInt("Mote.Push.Options", 7) & 63;
        internal static void SetOptions(int options)
        {
            options &= 63;
            PlayerPrefs.SetInt("Mote.Push.Options", options);
            PlayerPrefs.Save();
#if UNITY_ANDROID && !UNITY_EDITOR
            using var push = new AndroidJavaClass("com.openframe.mote.MotePush");
            push.CallStatic("options", AndroidApplication.currentActivity, options);
#endif
#if (UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR
            Focus(true);
#endif
        }

#if (UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR
        [Serializable] private class Device { public string token, locale; public int options; }
        private const string RegistrationKey = "Mote.Push.Registration.";
        private static int syncedOptions = -1;
        private static string syncedLocale;
        private static string owner, token;
        private static int generation;
        private static Task writes = Task.CompletedTask;

        internal static void RequestPermission()
        {
#if UNITY_ANDROID
            const string permission = "android.permission.POST_NOTIFICATIONS";
            using var build = new AndroidJavaClass("android.os.Build$VERSION");
            if (build.GetStatic<int>("SDK_INT") < 33 || Permission.HasUserAuthorizedPermission(permission)
                || PlayerPrefs.HasKey("Mote.Push.PermissionAsked")) return;
            Permission.RequestUserPermission(permission);
            PlayerPrefs.SetInt("Mote.Push.PermissionAsked", 1);
            PlayerPrefs.Save();
#else
            MoteApplePushRequestPermission();
#endif
        }

        internal static void Login(string player)
        {
            owner = player;
            token = PlayerPrefs.GetString(RegistrationKey + player, "");
            syncedOptions = -1;
            syncedLocale = null;
            generation++;
            Application.focusChanged -= Focus;
            Application.focusChanged += Focus;
            LocalizationSettings.SelectedLocaleChanged -= LanguageChanged;
            LocalizationSettings.SelectedLocaleChanged += LanguageChanged;
#if UNITY_ANDROID
            using var push = new AndroidJavaClass("com.openframe.mote.MotePush");
            push.CallStatic("account", AndroidApplication.currentActivity, player);
            push.CallStatic("options", AndroidApplication.currentActivity, Options);
#endif
            Focus(true);
        }

        internal static async Task Logout(bool accountDeleted = false)
        {
            string player = owner ?? PlanetApi.Player;
            generation++;
            owner = null;
            Application.focusChanged -= Focus;
            LocalizationSettings.SelectedLocaleChanged -= LanguageChanged;
#if UNITY_ANDROID
            using var push = new AndroidJavaClass("com.openframe.mote.MotePush");
            push.CallStatic("account", AndroidApplication.currentActivity, "");
            push.CallStatic("revoke", AndroidApplication.currentActivity);
#else
            MoteApplePushLogout();
#endif
            await writes;
            string previous = token;
            token = null;
            if (player == null) return;
            previous ??= PlayerPrefs.GetString(RegistrationKey + player, "");
            if (accountDeleted || string.IsNullOrEmpty(previous) || await Remove(previous))
            {
                PlayerPrefs.DeleteKey(RegistrationKey + player);
                PlayerPrefs.Save();
            }
        }

        private static async Task Save(int version, string next, Task pending)
        {
            await pending;
            if (version != generation || owner == null || owner != PlanetApi.Player) return;
            var player = owner;
            try
            {
                int settings = Options;
                string locale = LocalizationSettings.SelectedLocale?.Identifier.Code ?? "en";
                if (string.IsNullOrEmpty(next) || (settings & 1) == 0)
                {
                    if (!string.IsNullOrEmpty(token) && await Remove(token) && generation == version)
                    {
                        token = null;
                        PlayerPrefs.DeleteKey(RegistrationKey + player);
                        PlayerPrefs.Save();
                    }
                    return;
                }
                if (token == next && syncedOptions == settings && syncedLocale == locale) return;
                string previous = token;
                await PlanetApi.Send("social/push/device", "PUT", JsonUtility.ToJson(new Device { token = next, options = settings, locale = locale }));
                PlayerPrefs.SetString(RegistrationKey + player, next);
                PlayerPrefs.Save();
                token = next;
                if (!string.IsNullOrEmpty(previous) && previous != next) await Remove(previous);
                if (generation != version) return;
                syncedOptions = settings;
                syncedLocale = locale;
                if (generation == version && Options != settings) await Save(version, next, Task.CompletedTask);
            }
            catch (Exception e) { Debug.LogWarning("알림 기기 등록 실패: " + e.GetType().Name); }
        }

        private static async Task<bool> Remove(string value)
        {
            try
            {
                await PlanetApi.Send("social/push/device/remove", "POST", JsonUtility.ToJson(new Device { token = value }));
                return true;
            }
            catch (PlanetApi.RequestError e) when (e.Status == 410) { return true; }
            catch (Exception e) { Debug.LogWarning("알림 기기 해제 실패: " + e.GetType().Name); return false; }
        }

        private static void LanguageChanged(Locale _) => Focus(true);

        private static void Focus(bool focused)
        {
            if (!focused || owner == null) return;
#if UNITY_ANDROID
            RegisterAndroid(generation);
#else
            if ((Options & 1) == 0)
            {
                MoteApplePushLogout();
                writes = Save(generation, "", writes);
                return;
            }
            MoteApplePushRegister(generation, ReceiveAppleToken);
#endif
        }
#if UNITY_ANDROID
        [Preserve] private sealed class TokenResult : AndroidJavaProxy
        {
            internal readonly TaskCompletionSource<string> Result = new();
            internal TokenResult() : base("com.openframe.mote.MotePush$TokenResult") { }
            [Preserve] public void complete(string value) => Result.TrySetResult(value);
        }

        private static async void RegisterAndroid(int version)
        {
            try
            {
                var callback = new TokenResult();
                using var push = new AndroidJavaClass("com.openframe.mote.MotePush");
                push.CallStatic("register", AndroidApplication.currentActivity, callback);
                var value = await callback.Result.Task;
                if (generation != version) return;
                await (writes = Save(version, value, writes));
            }
            catch (Exception e) { Debug.LogWarning("Android 알림 등록 실패: " + e.GetType().Name); }
        }
#else
        [DllImport("__Internal")] private static extern void MoteApplePushRequestPermission();
        private delegate void AppleToken(int version, string value);
        [DllImport("__Internal")] private static extern void MoteApplePushRegister(int version, AppleToken callback);
        [DllImport("__Internal")] private static extern void MoteApplePushLogout();

        [AOT.MonoPInvokeCallback(typeof(AppleToken))]
        private static void ReceiveAppleToken(int version, string value)
        {
            writes = Save(version, value, writes);
        }
#endif
#else
        internal static void RequestPermission() { }
        internal static void Login(string player) { }
        internal static Task Logout(bool accountDeleted = false) => Task.CompletedTask;
#endif
    }
}
