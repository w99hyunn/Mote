using System;
using System.IO;
using Mote.UI;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;

namespace Mote.Planet
{
    public sealed class PlanetShare : MonoBehaviour
    {
        [SerializeField] private PlanetMenu menu;
        [SerializeField] private PlanetSocial social;
        [SerializeField] private PlanetTravel travel;
        [SerializeField] private PlanetShareSettings settings;
        [SerializeField] private Camera worldCamera, photoCamera;
        [SerializeField] private Canvas signatureCanvas;
        [SerializeField] private TMP_Text signature;
        [SerializeField] private RawImage preview;
        [SerializeField] private HoldableButton invite;
        [SerializeField] private Button sharePhoto, dismissBubble;
        [SerializeField] private GameObject photoDestinations, invitationHint;
        private float[] invitationView;
        private Texture2D photo;
        private string filename;

        private void Awake()
        {
            invite.onClick.AddListener(() => menu.ChooseInvitationRecipient(invitationView));
            invite.Held += () => ShowBubble(invitationHint);
            sharePhoto.onClick.AddListener(() => ShowBubble(photoDestinations.activeSelf ? null : photoDestinations));
            dismissBubble.onClick.AddListener(() => ShowBubble(null));
        }

        private void ShowBubble(GameObject bubble)
        {
            photoDestinations.SetActive(bubble == photoDestinations);
            invitationHint.SetActive(bubble == invitationHint);
            dismissBubble.gameObject.SetActive(bubble != null);
        }

        internal bool TryGoBack()
        {
            if (!dismissBubble.gameObject.activeSelf) return false;
            ShowBubble(null);
            return true;
        }

        public void Open()
        {
            if (menu.IsBusy || menu.IsTraveling) return;
            menu.Run(async () =>
            {
                string owner = menu.CurrentPlanet.owner ?? PlanetApi.Player;
                string handle = menu.IsVisiting ? travel.VisitedHandle : PlanetApi.MyProfile?.handle;
                if (string.IsNullOrWhiteSpace(handle) && !string.IsNullOrEmpty(owner))
                    handle = await social.ResolveHandle(owner);
                if (!this || owner != (menu.CurrentPlanet.owner ?? PlanetApi.Player) || menu.IsTraveling) return;
                if (string.IsNullOrWhiteSpace(handle))
                    throw new InvalidOperationException(MoteLocalization.Get("PlanetHandleMissing"));
                handle = "@" + handle.TrimStart('@');
                menu.ShowShare();
                try
                {
                    ReleasePhoto();
                    invitationView = owner == PlanetApi.Player ? menu.CaptureViewpoint() : null;
                    invite.gameObject.SetActive(invitationView != null);
                    ShowBubble(null);
                    photo = Capture(handle);
                    preview.texture = photo;
                    filename = handle + "-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff") + ".png";
                }
                catch { menu.ClosePanel(); throw; }
            });
        }

        private Texture2D Capture(string handle)
        {
            const int width = 1080, height = 1920;
            var rt = RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var previous = RenderTexture.active;
            Texture2D image = null;
            try
            {
                photoCamera.CopyFrom(worldCamera);
                photoCamera.enabled = false;
                photoCamera.transform.SetPositionAndRotation(worldCamera.transform.position, worldCamera.transform.rotation);
                photoCamera.targetTexture = rt;
                photoCamera.aspect = (float)width / height;
                photoCamera.cullingMask = (worldCamera.cullingMask & ~(1 << LayerMask.NameToLayer("UI"))) | (1 << signature.gameObject.layer);
                signature.text = handle;
                signatureCanvas.gameObject.SetActive(true);
                Canvas.ForceUpdateCanvases();
                signature.ForceMeshUpdate();
                RenderPipeline.SubmitRenderRequest(photoCamera, new UniversalRenderPipeline.SingleCameraRequest { destination = rt });
                RenderTexture.active = rt;
                image = new Texture2D(width, height, TextureFormat.RGB24, false);
                image.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                image.Apply(false, false);
                return image;
            }
            catch { if (image) Destroy(image); throw; }
            finally
            {
                signatureCanvas.gameObject.SetActive(false);
                photoCamera.targetTexture = null;
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(rt);
            }
        }

        public void ShareImage() => Share(false);
        public void ShareStory() => Share(true);

        private void Share(bool story)
        {
            ShowBubble(null);
            if (!photo) return;
            try
            {
#if UNITY_EDITOR
                string path = UnityEditor.EditorUtility.SaveFilePanel(MoteLocalization.Get("SaveSharedImage"), "", filename, "png");
                if (!string.IsNullOrEmpty(path)) File.WriteAllBytes(path, photo.EncodeToPNG());
#elif UNITY_ANDROID || UNITY_IOS
                string appId = settings.MetaAppId;
                if (story && (string.IsNullOrEmpty(appId) || !System.Text.RegularExpressions.Regex.IsMatch(appId, @"\A[0-9]+\z")))
                    throw new InvalidOperationException(MoteLocalization.Get("InstagramPending"));
                string path = Path.Combine(Application.temporaryCachePath, "MoteShares", filename);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                foreach (string old in Directory.EnumerateFiles(Path.GetDirectoryName(path), "*.png"))
                    if (File.GetLastWriteTimeUtc(old) < DateTime.UtcNow.AddDays(-1)) File.Delete(old);
                if (!File.Exists(path)) File.WriteAllBytes(path, photo.EncodeToPNG());
#if UNITY_ANDROID
                var activity = UnityEngine.Android.AndroidApplication.currentActivity;
                bool opened = activity.Call<bool>("sharePlanetImage", path, story, appId ?? "");
#else
                bool opened = MoteSharePlanet(path, story ? 1 : 0, appId ?? "") != 0;
#endif
                if (!opened) throw new InvalidOperationException(story ? MoteLocalization.Get("InstallInstagram") : MoteLocalization.Get("ShareMenuFailed"));
#else
                string path = Path.Combine(Application.persistentDataPath, filename);
                File.WriteAllBytes(path, photo.EncodeToPNG());
                SystemUI.ShowNotice(MoteLocalization.Get("ImageSavedTitle"), path);
#endif
            }
            catch (Exception ex)
            {
                Debug.LogWarning("Planet share: " + ex.GetType().Name);
                SystemUI.ShowNotice(MoteLocalization.Get("SharePlanet"), ex is InvalidOperationException ? ex.Message : MoteLocalization.Get("ShareFailed"));
            }
        }

#if UNITY_IOS && !UNITY_EDITOR
        [System.Runtime.InteropServices.DllImport("__Internal")]
        private static extern int MoteSharePlanet(string path, int story, string appId);
#endif

        private void OnDisable()
        {
            ShowBubble(null);
            ReleasePhoto();
        }
        private void ReleasePhoto()
        {
            preview.texture = null;
            if (photo) Destroy(photo);
            photo = null;
        }
    }
}
