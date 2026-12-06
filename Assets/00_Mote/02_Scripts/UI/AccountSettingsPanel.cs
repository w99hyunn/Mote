using System;
using System.Threading.Tasks;
using TMPro;
using Unity.Services.Authentication;
using Unity.Services.Core;
using UnityEngine;
using UnityEngine.UI;

namespace Mote.UI
{
    public sealed class AccountSettingsPanel : MonoBehaviour
    {
        [SerializeField] private ServerSettings settings;
        [SerializeField] private TMP_Text uid, google, playGames;
        [SerializeField] private Button copy;
        [SerializeField] private Image copyIcon;
        [SerializeField] private Sprite copySymbol, checkSymbol;

        [SerializeField] private Button linkGoogle, linkGames, withdraw, restore;
        [SerializeField] private Button adsPrivacy;
        [SerializeField] private Mote.Planet.PlanetShop shop;
        private bool restoring;
        [SerializeField] private Animator providerTransition;
        [SerializeField] private CanvasGroup providerResults;
        private static readonly int Checking = Animator.StringToHash("Base Layer.Checking");
        private static readonly int Result = Animator.StringToHash("Base Layer.Result");
        private int presentationRevision;
        private bool linking;
        private string player;
        private Task<PlayerInfo> query;
        private PlayerInfo verified;
        private float checkedAt;
        private int version;

        private void Awake()
        {
            restore.onClick.AddListener(RestorePurchases);
            withdraw.onClick.AddListener(ConfirmWithdrawal);
            adsPrivacy.gameObject.SetActive(Application.platform == RuntimePlatform.Android);
            adsPrivacy.onClick.AddListener(Mote.Planet.PlanetBanner.ChangeConsent);
            copy.onClick.AddListener(CopyUid);
            linkGoogle.onClick.AddListener(() => Link(false));
            linkGames.onClick.AddListener(() => Link(true));
        }
        private void OnDisable() => version++;

        private bool withdrawing;

        private async void RestorePurchases()
        {
            var id = player;
            if (restoring || withdrawing || linking || id == null) return;
            restoring = true;
            restore.interactable = false;
            MobileButton.SetWorking(restore, true);
            string message;
            try { message = await shop.Restore(id); }
            catch (OperationCanceledException) { return; }
            catch (Exception) { message = MoteLocalization.Get("RestoreFailed"); }
            finally
            {
                if (this)
                {
                    restoring = false;
                    MobileButton.SetWorking(restore, false);
                    restore.interactable = player != null;
                }
            }
            if (this && isActiveAndEnabled && id == Mote.Planet.PlanetApi.Player)
                SystemUI.ShowNotice(MoteLocalization.Get("RestorePurchases"), message);
        }

        private void ConfirmWithdrawal()
        {
            var id = player;
            if (restoring || withdrawing || linking || id == null || id != Mote.Planet.PlanetApi.Player) return;
            SystemUI.Confirm(MoteLocalization.Get("DeleteAccount"), MoteLocalization.Get("DeleteAccountQuestion"), MoteLocalization.Get("DeleteAccountAction"), () => Withdraw(id));
        }

        private async void Withdraw(string id)
        {
            if (withdrawing || linking || id != Mote.Planet.PlanetApi.Player) return;
            withdrawing = true;
            MobileButton.SetWorking(withdraw, true);
            withdraw.interactable = linkGoogle.interactable = linkGames.interactable = false;
            var history = Mote.Planet.PlanetApi.CreateHistoryCache(id);
            try
            {
                await Mote.Planet.PlanetApi.Send("me/account", "DELETE");
            }
            catch (Exception)
            {
                if (this)
                {
                    withdrawing = false;
                    MobileButton.SetWorking(withdraw, false);
                    if (isActiveAndEnabled) OnEnable();
                    SystemUI.ShowNotice(MoteLocalization.Get("DeleteAccount"), MoteLocalization.Get("DeleteAccountFailed"));
                }
                return;
            }
            if (history != null)
            {
                try { await history.Erase(); }
                catch (System.IO.IOException e) { Debug.LogWarning(e.GetType().Name); }
            }
            if (id != AuthenticationService.Instance.PlayerId) return;
            await Mote.Planet.MobileDevicePush.Logout(true);
            AuthenticationService.Instance.SignOut(true);
            Mote.Planet.PlanetApi.SetLogin(null);
            PlayerPrefs.DeleteKey(AccountMenu.LastProfileKey);
            PlayerPrefs.SetString(AccountMenu.LastProviderKey, AccountMenu.SignedOut);
            PlayerPrefs.Save();
            await SystemUI.LoadSceneAsync("Main");
        }

        private void CopyUid()
        {
            if (string.IsNullOrEmpty(player) || player != AuthenticationService.Instance.PlayerId) return;
            GUIUtility.systemCopyBuffer = player;
            copyIcon.sprite = checkSymbol;
        }

        private async void OnEnable()
        {
            int token = ++version;
            var auth = UnityServices.State == ServicesInitializationState.Initialized ? AuthenticationService.Instance : null;
            string id = auth != null && auth.IsSignedIn ? auth.PlayerId : null;
            if (id != player)
            {
                player = id;
                query = null;
                verified = null;
            }
            linkGoogle.gameObject.SetActive(false);
            linkGames.gameObject.SetActive(false);
            uid.text = id ?? MoteLocalization.Get("CheckAfterLogin");
            copy.interactable = id != null;
            restore.interactable = id != null && !restoring && !withdrawing && !linking;
            withdraw.interactable = id != null && !linking && !withdrawing;
            copyIcon.sprite = copySymbol;
            if (id == null)
            {
                google.text = playGames.text = MoteLocalization.Get("LoginRequired");
                PresentProviders(false);
                return;
            }
            if (verified != null && Time.unscaledTime - checkedAt < 30f)
            {
                ShowLinks(verified);
                PresentProviders(false);
                return;
            }
            PresentProviders(true);
            try
            {
                if (query == null || query.IsCompleted) query = auth.GetPlayerInfoAsync();
                var info = await query;
                if (!this || version != token || id != auth.PlayerId || info.Id != id) return;
                verified = info;
                checkedAt = Time.unscaledTime;
                ShowLinks(info);
                PresentProviders(false);
            }
            catch (Exception)
            {
                if (!this || version != token) return;
                if (verified != null) ShowLinks(verified);
                else google.text = playGames.text = MoteLocalization.Get("CheckFailed");
                PresentProviders(false);
            }
        }

        private void PresentProviders(bool checking)
        {
            providerResults.interactable = providerResults.blocksRaycasts = !checking;
            StartCoroutine(TransitionWhenVisible(checking ? Checking : Result, version, ++presentationRevision));
        }

        private System.Collections.IEnumerator TransitionWhenVisible(int state, int token, int revision)
        {
            if (!providerTransition.isActiveAndEnabled || !providerTransition.isInitialized) yield return null;
            if (version == token && revision == presentationRevision && providerTransition.isActiveAndEnabled)
                providerTransition.CrossFadeInFixedTime(state, 0.18f, 0);
        }

        private void ShowLinks(PlayerInfo info)
        {
            ShowProvider(linkGoogle,google,!string.IsNullOrEmpty(info.GetOpenIdConnectId(settings.GoogleProvider)));
            ShowProvider(linkGames,playGames,!string.IsNullOrEmpty(info.GetGooglePlayGamesId()));
        }

        private void ShowProvider(Button button, TMP_Text status, bool linked)
        {
            status.text = linked ? MoteLocalization.Get("Linked") : "";
            button.gameObject.SetActive(!linked);
            button.interactable = !linking && !withdrawing;
        }

        private async void Link(bool games)
        {
            if(restoring || withdrawing || linking || verified == null || SystemUI.PopupCapturesInput) return;
            var auth = AuthenticationService.Instance;
            string id = player;
            if(!auth.IsAuthorized || auth.PlayerId != id) return;
            int token = version;
            linking = true;
            withdraw.interactable = false;
            linkGames.interactable = linkGoogle.interactable = false;
            var activeButton = games ? linkGames : linkGoogle;
            activeButton.gameObject.SetActive(false);
            (games ? playGames : google).text = MoteLocalization.Get("Linking");
            try
            {
                string credential = games ? await GoogleCredentials.PlayGames() :
                    await GoogleCredentials.Google(settings,destroyCancellationToken);
                if(!this || token != version || !auth.IsAuthorized || auth.PlayerId != id) return;
                if(games) await auth.LinkWithGooglePlayGamesAsync(credential);
                else await auth.LinkWithOpenIdConnectAsync(settings.GoogleProvider,credential);
                if(!auth.IsAuthorized || auth.PlayerId != id) return;
                if(PlayerPrefs.GetString(AccountMenu.LastProviderKey) == "Guest")
                    AccountMenu.RememberLogin(games ? "GPGS" : "Google",auth.Profile);
                if(!this) return;
                verified = null;
                query = null;
            }
            catch(OperationCanceledException) { }
            catch(Exception ex)
            {
                if(this && token == version)
                {
                    string message = ex is PlatformNotSupportedException
                        ? (games ? MoteLocalization.Get("AndroidGamesLink") : MoteLocalization.Get("GoogleLinkUnavailable"))
                        : ex is RequestFailedException error && error.ErrorCode == AuthenticationErrorCodes.AccountAlreadyLinked
                            ? MoteLocalization.Get("AlreadyLinked")
                            : MoteLocalization.Get("LinkFailed");
                    SystemUI.ShowNotice(MoteLocalization.Get("LinkAccount"),message);
                }
            }
            finally
            {
                if(this)
                {
                    linking = false;
                    if(isActiveAndEnabled) OnEnable();
                }
            }
        }
    }
}
