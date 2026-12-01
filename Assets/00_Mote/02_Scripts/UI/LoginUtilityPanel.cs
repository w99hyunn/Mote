using UnityEngine;
using UnityEngine.UI;

namespace DoHwa.UI
{
    public sealed class LoginUtilityPanel : MonoBehaviour
    {
        [SerializeField] private GameObject settings;
        [SerializeField] private Slider volume;
        [SerializeField] private Canvas[] underlayCanvases;
        private int transition;
        private UiPanelReveal settingsReveal;

        private void Awake()
        {
            settings.TryGetComponent<UiPanelReveal>(out var reveal);
            settingsReveal = reveal;
        }
        [SerializeField] private SceneScreen screen;

        private void OnEnable() => screen.BackHandler = CloseTopPopup;
        private void OnDisable() => screen.BackHandler = null;

        public bool CloseTopPopup()
        {
            if(settings.activeSelf){CloseSettings();return true;}
            return false;
        }
        public void OpenSettings()
        {
            volume.SetValueWithoutNotify(AudioListener.volume);
            ++transition;
            foreach (var canvas in underlayCanvases) canvas.enabled = false;
            if (!settings.activeSelf) settings.SetActive(true);
            else settingsReveal.Replay();
        }

        public void OpenNotices() => SystemUI.ShowNotices();
        public void OpenLanguage() => SystemUI.ShowLanguage();
        public async void CloseSettings()
        {
            int current = ++transition;
            await settingsReveal.HideAsync();
            if(settings && current == transition)
            {
                settings.SetActive(false);
                foreach(var canvas in underlayCanvases)canvas.enabled=true;
            }
        }
        public void SetVolume(float value) => AudioListener.volume = value;
    }
}
