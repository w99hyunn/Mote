using Mote.Planet;
using TMPro;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;
using UnityEngine.UI;

namespace Mote.UI
{
    public sealed class NotificationSettingsPanel : MonoBehaviour
    {
        [SerializeField] private TMP_Text[] values;
        [SerializeField] private Button[] previous, next;
        [SerializeField] private Button apply, revert;
        private int draft;
        private CanvasGroup applyVisual, revertVisual;

        private void Awake()
        {
            apply.TryGetComponent<CanvasGroup>(out var applyGroup);
            revert.TryGetComponent<CanvasGroup>(out var revertGroup);
            applyVisual = applyGroup;
            revertVisual = revertGroup;

            for (int i = 0; i < values.Length; i++)
            {
                int bit = 1 << i;
                previous[i].onClick.AddListener(() => Toggle(bit));
                next[i].onClick.AddListener(() => Toggle(bit));
            }
            apply.onClick.AddListener(() => { MobileDevicePush.SetOptions(draft); Refresh(); });
            revert.onClick.AddListener(Restore);
        }

        private void OnEnable()
        {
            LocalizationSettings.SelectedLocaleChanged += RefreshLanguage;
            Restore();
        }
        private void OnDisable() => LocalizationSettings.SelectedLocaleChanged -= RefreshLanguage;
        private void RefreshLanguage(Locale _) => Refresh();
        private void Restore() { draft = MobileDevicePush.Options; Refresh(); }
        private void Toggle(int bit) { draft ^= bit; Refresh(); }

        private void Refresh()
        {
            for (int i = 0; i < values.Length; i++)
            {
                bool bitSet = (draft & (1 << i)) != 0;
                bool enabled = i < 3 ? bitSet : !bitSet;
                values[i].text = enabled ? MoteLocalization.Get("On") : MoteLocalization.Get("Off");
                bool preview = i == 1 || i == 2;
                bool available = i == 0 || ((draft & 1) != 0 && (!preview || (draft & 8) == 0));
                previous[i].interactable = next[i].interactable = available;
                values[i].alpha = available ? 1f : 0.5f;
            }
            apply.interactable = revert.interactable = draft != MobileDevicePush.Options;
            applyVisual.alpha = apply.interactable ? 1f : 0.55f;
            revertVisual.alpha = revert.interactable ? 1f : 0.55f;
        }
    }
}
