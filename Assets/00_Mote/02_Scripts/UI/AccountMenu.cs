using Unity.Services.Authentication;
using UnityEngine;

namespace DoHwa.UI
{
    public sealed class AccountMenu : MonoBehaviour
    {
        internal const string SignedOut = "SignedOut";
        internal const string LastProviderKey = "Mote.Auth.LastProvider";

        internal const string LastProfileKey = "Mote.Auth.LastProfile";
        internal static void RememberLogin(string provider, string profile)
        {
            PlayerPrefs.SetString(LastProviderKey, provider);
            PlayerPrefs.SetString(LastProfileKey, profile);
            PlayerPrefs.Save();
        }

        public void ConfirmLogout() =>
            SystemUI.Confirm("로그아웃", "로그아웃하시겠습니까?", "로그아웃", Logout);

        private async void Logout()
        {
            if (Unity.Services.Core.UnityServices.State == Unity.Services.Core.ServicesInitializationState.Initialized)
            {
                await DoHwa.Planet.MobileDevicePush.Logout();
                var auth = AuthenticationService.Instance;
                if (auth.IsSignedIn) auth.SignOut(clearCredentials: auth.Profile != "guest" || PlayerPrefs.GetString(LastProviderKey) != "Guest");
            }
            DoHwa.Planet.PlanetApi.SetLogin(null);
            PlayerPrefs.SetString(LastProviderKey, SignedOut);
            PlayerPrefs.Save();
            await SystemUI.LoadSceneAsync("Main");
        }
    }
}
