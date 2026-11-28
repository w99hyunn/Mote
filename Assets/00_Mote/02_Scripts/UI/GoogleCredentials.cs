using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
#if UNITY_ANDROID
using GooglePlayGames;
using GooglePlayGames.BasicApi;
using UnityEngine.Scripting;
#endif

namespace DoHwa.UI
{
    internal static class GoogleCredentials
    {
        internal static Task<string> Google(ServerSettings settings, CancellationToken cancel)
        {
#if UNITY_EDITOR || UNITY_STANDALONE
            return DesktopGoogleLogin.GetToken(settings.Endpoint, cancel);
#elif UNITY_ANDROID
            return GetGoogleToken();
#else
            throw new PlatformNotSupportedException();
#endif
        }

        internal static Task<string> PlayGames()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return GetGamesCode();
#else
            throw new PlatformNotSupportedException();
#endif
        }

#if UNITY_ANDROID
        private static async Task<string> GetGoogleToken()
        {
            var callback = new TokenCallback();
            using var bridge = new AndroidJavaClass("com.openframe.mote.auth.MoteGoogleLogin");
            bridge.CallStatic("signIn", UnityEngine.Android.AndroidApplication.currentActivity,
                PlayGamesSettings.LoadInstance().WebClientId, callback);
            try { return await callback.Result.Task; }
            finally { GC.KeepAlive(callback); }
        }

        [Preserve]
        private sealed class TokenCallback : AndroidJavaProxy
        {
            internal readonly TaskCompletionSource<string> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
            internal TokenCallback() : base("com.openframe.mote.auth.MoteGoogleLogin$Callback") { }
            [Preserve] public void success(string token) => Result.TrySetResult(token);
            [Preserve] public void failure(string reason)
            {
                if (reason == "Canceled") Result.TrySetCanceled();
                else Result.TrySetException(new InvalidOperationException(reason));
            }
        }

        private static async Task<string> GetGamesCode()
        {
            var games = PlayGamesPlatform.Instance;
            if (!games.IsAuthenticated())
            {
                var login = new TaskCompletionSource<SignInStatus>();
                games.ManuallyAuthenticate(status => login.TrySetResult(status));
                var status = await login.Task;
                if (status == SignInStatus.Canceled) throw new OperationCanceledException();
                if (status != SignInStatus.Success) throw new InvalidOperationException(status.ToString());
            }
            var access = new TaskCompletionSource<string>();
            games.RequestServerSideAccess(false, code => access.TrySetResult(code));
            string result = await access.Task;
            if (string.IsNullOrEmpty(result)) throw new InvalidOperationException("Missing authorization code.");
            return result;
        }
#endif
    }
}
