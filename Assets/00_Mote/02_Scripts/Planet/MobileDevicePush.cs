using System;
using System.Threading.Tasks;
using UnityEngine;
#if UNITY_ANDROID
using UnityEngine.Android;
using UnityEngine.Scripting;
#elif UNITY_IOS
using System.Runtime.InteropServices;
#endif

namespace DoHwa.Planet
{
    internal static class MobileDevicePush
    {
        internal static int Options => PlayerPrefs.GetInt("Mote.Push.Options", 7) & 63;
        internal static void SetOptions(int options)
        {
            PlayerPrefs.SetInt("Mote.Push.Options", options);
            PlayerPrefs.Save();
#if UNITY_ANDROID && !UNITY_EDITOR
            using var push = new AndroidJavaClass("com.openframe.mote.MotePush");
            push.CallStatic("options", AndroidApplication.currentActivity, options);
#endif
#if (UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR
            if (owner != null && token != null) writes = Save(generation, token, writes);
#endif
        }

#if (UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR
        [Serializable] private class Device { public string token; public int options; }
        private static int syncedOptions = -1;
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
            token = null;
            generation++;
            Application.focusChanged -= Focus;
            Application.focusChanged += Focus;
#if UNITY_ANDROID
            using var push = new AndroidJavaClass("com.openframe.mote.MotePush");
            push.CallStatic("account", AndroidApplication.currentActivity, player);
#endif
            Focus(true);
        }

        internal static async Task Logout(bool accountDeleted = false)
        {
            generation++;
            owner = null;
            Application.focusChanged -= Focus;
#if UNITY_ANDROID
            using var push = new AndroidJavaClass("com.openframe.mote.MotePush");
            push.CallStatic("account", AndroidApplication.currentActivity, "");
#else
            MoteApplePushLogout();
#endif
            await writes;
            string previous = token;
            token = null;
            if (accountDeleted || previous == null) return;
            try { await PlanetApi.Send("social/push/device/remove", "POST", JsonUtility.ToJson(new Device { token = previous })); }
            catch (Exception e) { Debug.LogWarning("알림 기기 해제 실패: " + e.GetType().Name); }
        }

        private static async Task Save(int version, string next, Task pending)
        {
            await pending;
            if (version != generation || owner == null || owner != PlanetApi.Player ||
                string.IsNullOrEmpty(next) || (token == next && syncedOptions == Options)) return;
            try
            {
                int settings = Options;
                await PlanetApi.Send("social/push/device", "PUT", JsonUtility.ToJson(new Device { token = next, options = settings }));
                token = next;
                syncedOptions = settings;
                if (generation == version && Options != settings) await Save(version, next, Task.CompletedTask);
            }
            catch (Exception e) { Debug.LogWarning("알림 기기 등록 실패: " + e.GetType().Name); }
        }

        private static void Focus(bool focused)
        {
            if (!focused || owner == null) return;
#if UNITY_ANDROID
            RegisterAndroid(generation);
#else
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
                if (string.IsNullOrEmpty(value) || generation != version) return;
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