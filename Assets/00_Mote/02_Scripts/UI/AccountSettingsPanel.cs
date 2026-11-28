using System;
using System.Threading.Tasks;
using TMPro;
using Unity.Services.Authentication;
using Unity.Services.Core;
using UnityEngine;
using UnityEngine.UI;

namespace DoHwa.UI
{
    public sealed class AccountSettingsPanel : MonoBehaviour
    {
        [SerializeField] private ServerSettings settings;
        [SerializeField] private TMP_Text uid, google, playGames;
        [SerializeField] private Button copy;
        [SerializeField] private Image copyIcon;
        [SerializeField] private Sprite copySymbol, checkSymbol;

        [SerializeField] private Button linkGoogle, linkGames;
        private bool linking;
        private string player;
        private Task<PlayerInfo> query;
        private PlayerInfo verified;
        private float checkedAt;
        private int version;

        private void Awake()
        {
            copy.onClick.AddListener(CopyUid);
            linkGoogle.onClick.AddListener(() => Link(false));
            linkGames.onClick.AddListener(() => Link(true));
        }
        private void OnDisable() => version++;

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
            uid.text = id ?? "로그인 후 확인";
            copy.interactable = id != null;
            copyIcon.sprite = copySymbol;
            if (id == null)
            {
                google.text = playGames.text = "로그인 필요";
                return;
            }
            if (verified != null)
            {
                ShowLinks(verified);
                if (Time.unscaledTime - checkedAt < 30f) return;
            }
            else google.text = playGames.text = "확인 중";
            try
            {
                if (query == null || query.IsCompleted) query = auth.GetPlayerInfoAsync();
                var info = await query;
                if (!this || version != token || id != auth.PlayerId || info.Id != id) return;
                verified = info;
                checkedAt = Time.unscaledTime;
                ShowLinks(info);
            }
            catch (Exception)
            {
                if (this && version == token && verified == null)
                    google.text = playGames.text = "확인 실패";
            }
        }

        private void ShowLinks(PlayerInfo info)
        {
            ShowProvider(linkGoogle,google,!string.IsNullOrEmpty(info.GetOpenIdConnectId(settings.GoogleProvider)));
            ShowProvider(linkGames,playGames,!string.IsNullOrEmpty(info.GetGooglePlayGamesId()));
        }

        private void ShowProvider(Button button, TMP_Text status, bool linked)
        {
            status.text = linked ? "연동됨" : "";
            button.gameObject.SetActive(!linked);
            button.interactable = !linking;
        }

        private async void Link(bool games)
        {
            if(linking || verified == null || SystemUI.PopupCapturesInput) return;
            var auth = AuthenticationService.Instance;
            string id = player;
            if(!auth.IsAuthorized || auth.PlayerId != id) return;
            int token = version;
            linking = true;
            linkGames.interactable = linkGoogle.interactable = false;
            var activeButton = games ? linkGames : linkGoogle;
            activeButton.gameObject.SetActive(false);
            (games ? playGames : google).text = "연동 중";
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
                        ? (games ? "Google Play Games는 Android에서 연동할 수 있어요." : "이 기기에서는 Google 연동을 지원하지 않아요.")
                        : ex is RequestFailedException error && error.ErrorCode == AuthenticationErrorCodes.AccountAlreadyLinked
                            ? "이미 다른 플레이어에 연동된 계정이에요."
                            : "계정을 연동하지 못했어요. 다시 시도해 주세요.";
                    SystemUI.ShowNotice("계정 연동",message);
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
