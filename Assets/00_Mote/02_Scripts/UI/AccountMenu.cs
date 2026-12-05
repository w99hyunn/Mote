using Unity.Services.Authentication;
using UnityEngine;

namespace Mote.UI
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
            SystemUI.Confirm(MoteLocalization.Get("Logout"), MoteLocalization.Get("RegardingLogout"), MoteLocalization.Get("Logout"), Logout);

        private async void Logout()
        {
            if (Unity.Services.Core.UnityServices.State == Unity.Services.Core.ServicesInitializationState.Initialized)
            {
                await Mote.Planet.MobileDevicePush.Logout();
                var auth = AuthenticationService.Instance;
                if (auth.IsSignedIn) auth.SignOut(clearCredentials: auth.Profile != "guest" || PlayerPrefs.GetString(LastProviderKey) != "Guest");
            }
            Mote.Planet.PlanetApi.SetLogin(null);
            PlayerPrefs.SetString(LastProviderKey, SignedOut);
            PlayerPrefs.Save();
            await SystemUI.LoadSceneAsync("Main");
        }
    }
}
