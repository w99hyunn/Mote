using System;
using TMPro;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;
using UnityEngine.UI;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Mote.UI
{
    public sealed class DisplaySettingsPanel : MonoBehaviour
    {
        [SerializeField] private TMP_Text[] values;
        [SerializeField] private Button[] previous, next;
        [SerializeField] private Button apply, revert;
        [SerializeField] private TMP_Text status;
        [SerializeField] private Slider volume;

        private const string DisplayKey = "Settings.MobileDisplay";
        private const string VolumeKey = "Settings.Volume";
        // Keep the three previously saved quality indices unchanged.
        private const int ShadowsOff = 3;
        private enum Row { FrameRate, Texture, KeepAwake, Shadow, DistanceBlur }

        [Serializable]
        private struct Options
        {
            public int fps, texture, shadow;
            public bool keepAwake, distanceBlur;
        }

        private static Options current;
        internal static bool DistanceBlurEnabled => current.distanceBlur;
        internal static event Action<bool> DistanceBlurChanged;
        private static UniversalRenderPipelineAsset runtimePipeline;
        private static RenderPipelineAsset originalPipeline;
        private static float defaultShadowDistance;
        private Options pending;
        private string statusKey;
        private CanvasGroup applyVisual;
        private bool HasChanges => pending.fps != current.fps || pending.texture != current.texture ||
                                   pending.keepAwake != current.keepAwake || pending.shadow != current.shadow ||
                                   pending.distanceBlur != current.distanceBlur;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Restore()
        {
            AudioListener.volume = Mathf.Clamp01(PlayerPrefs.GetFloat(VolumeKey, 1f));
            current = new Options
            {
                fps = 60, shadow = 1, distanceBlur = true, texture = QualitySettings.globalTextureMipmapLimit
            };

            // Older display saves share the fps and texture fields.
            string json = PlayerPrefs.GetString(DisplayKey, PlayerPrefs.GetString("Settings.Display", ""));
            if (!string.IsNullOrEmpty(json))
            {
                try { current = ReadOptions(json, current); }
                catch (ArgumentException) { /* Keep defaults for a damaged save. */ }
            }
            current.fps = current.fps >= 60 ? 60 : 30;
            current.shadow = Mathf.Clamp(current.shadow, 0, ShadowsOff);
            current.texture = Mathf.Clamp(current.texture, 0, 2);
            ApplyToDevice();
        }

        private static Options ReadOptions(string json, Options defaults)
        {
            object boxed = defaults;
            JsonUtility.FromJsonOverwrite(json, boxed);
            return (Options)boxed;
        }

        private static void ApplyToDevice()
        {
            var pipeline = (UniversalRenderPipelineAsset)GraphicsSettings.currentRenderPipeline;
            bool shadowsEnabled = current.shadow != ShadowsOff;
            int resolution = shadowsEnabled ? 1024 << current.shadow : pipeline.mainLightShadowmapResolution;
            float enabledDistance = runtimePipeline ? defaultShadowDistance : pipeline.shadowDistance;
            float distance = shadowsEnabled ? enabledDistance : 0f;
            if (pipeline.mainLightShadowmapResolution != resolution || pipeline.shadowDistance != distance)
            {
                if (!runtimePipeline)
                {
                    originalPipeline = QualitySettings.renderPipeline;
                    defaultShadowDistance = pipeline.shadowDistance;
                    runtimePipeline = Instantiate(pipeline);
                    QualitySettings.renderPipeline = runtimePipeline;
                    Application.quitting += ReleasePipeline;
                }
                runtimePipeline.mainLightShadowmapResolution = resolution;
                runtimePipeline.shadowDistance = distance;
            }
            Application.targetFrameRate = current.fps;
            QualitySettings.globalTextureMipmapLimit = current.texture;
            if (Application.isMobilePlatform)
                Screen.sleepTimeout = current.keepAwake ? SleepTimeout.NeverSleep : SleepTimeout.SystemSetting;
        }

        private static void ReleasePipeline()
        {
            Application.quitting -= ReleasePipeline;
            QualitySettings.renderPipeline = originalPipeline;
            Destroy(runtimePipeline);
            runtimePipeline = null;
        }

        private void Awake()
        {
            for (int i = 0; i < values.Length; i++)
            {
                Row row = (Row)i;
                previous[i].onClick.AddListener(() => Change(row, -1));
                next[i].onClick.AddListener(() => Change(row, 1));
            }
            apply.TryGetComponent<CanvasGroup>(out var group);
            applyVisual = group;
            apply.onClick.AddListener(Apply);
            revert.onClick.AddListener(Revert);
            volume.onValueChanged.AddListener(SaveVolume);
        }

        private void OnEnable()
        {
            pending = current;
            volume.SetValueWithoutNotify(AudioListener.volume);
            statusKey = null;
            LocalizationSettings.SelectedLocaleChanged += RefreshLanguage;
            RefreshLanguage(null);
        }

        private void OnDisable() => LocalizationSettings.SelectedLocaleChanged -= RefreshLanguage;

        private void RefreshLanguage(Locale _)
        {
            status.text = statusKey == null ? string.Empty : MoteLocalization.Get(statusKey);
            Refresh();
        }

        private void Change(Row row, int direction)
        {
            switch (row)
            {
                case Row.FrameRate: pending.fps = pending.fps == 30 ? 60 : 30; break;
                case Row.Texture: pending.texture = (pending.texture + direction + 3) % 3; break;
                case Row.DistanceBlur: pending.distanceBlur = !pending.distanceBlur; break;
                case Row.Shadow: pending.shadow = (pending.shadow + direction + 4) % 4; break;
                case Row.KeepAwake: pending.keepAwake = !pending.keepAwake; break;
            }
            statusKey = HasChanges ? "ApplyChanges" : null;
            RefreshLanguage(null);
        }

        private void Refresh()
        {
            apply.interactable = HasChanges;
            applyVisual.alpha = apply.interactable ? 1f : 0.55f;
            values[(int)Row.FrameRate].text = pending.fps + " FPS";
            values[(int)Row.Texture].text = pending.texture switch { 0 => MoteLocalization.Get("High"), 1 => MoteLocalization.Get("Medium"), _ => MoteLocalization.Get("Low") };
            values[(int)Row.DistanceBlur].text = pending.distanceBlur ? MoteLocalization.Get("On") : MoteLocalization.Get("Off");
            values[(int)Row.Shadow].text = pending.shadow switch { ShadowsOff => MoteLocalization.Get("TurnOff"), 0 => MoteLocalization.Get("Low"), 1 => MoteLocalization.Get("Medium"), _ => MoteLocalization.Get("High") };
            values[(int)Row.KeepAwake].text = pending.keepAwake ? MoteLocalization.Get("AlwaysOn") : MoteLocalization.Get("DeviceDefault");
        }


        private void Apply()
        {
            if (!HasChanges) return;
            bool blurChanged = current.distanceBlur != pending.distanceBlur;
            current = pending;
            if (blurChanged) DistanceBlurChanged?.Invoke(current.distanceBlur);
            ApplyToDevice();
            PlayerPrefs.SetString(DisplayKey, JsonUtility.ToJson(current));
            PlayerPrefs.Save();
            statusKey = "SettingsSaved";
            RefreshLanguage(null);
        }

        private void Revert()
        {
            pending = current;
            statusKey = "ChangesCancelled";
            RefreshLanguage(null);
        }

        private static void SaveVolume(float value)
        {
            AudioListener.volume = value;
            PlayerPrefs.SetFloat(VolumeKey, value);
        }

        private void OnApplicationPause(bool paused)
        {
            if (paused) PlayerPrefs.Save();
        }
    }
}
