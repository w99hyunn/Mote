using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.Localization.Metadata;
using UnityEngine.Localization.Settings;

namespace Mote.UI
{
    public sealed class LanguageSettingsPanel : MonoBehaviour
    {
        [SerializeField] private LanguageOptionRow optionTemplate;
        private readonly List<LanguageOptionRow> options = new();

        private void Awake()
        {
            var locales = new List<Locale>(LocalizationSettings.AvailableLocales.Locales);
            locales.Sort();
            foreach (var locale in locales)
            {
                var option = Instantiate(optionTemplate, optionTemplate.transform.parent);
                option.Bind(locale);
                option.gameObject.SetActive(true);
                options.Add(option);
            }
        }

        private void OnEnable()
        {
            LocalizationSettings.SelectedLocaleChanged += UpdateSelection;
            UpdateSelection(LocalizationSettings.SelectedLocale);
        }

        private void OnDisable() => LocalizationSettings.SelectedLocaleChanged -= UpdateSelection;

        private void UpdateSelection(Locale locale)
        {
            foreach (var option in options)
                option.UpdateSelection(locale);
        }
    }

    [Serializable]
    [Metadata(AllowedTypes = MetadataType.Locale, AllowMultiple = false, MenuItem = "Language Name Font")]
    public sealed class LanguageNameFont : IMetadata
    {
        [SerializeField] private TMP_FontAsset font;

        public TMP_FontAsset Font { get => font; set => font = value; }
    }
}
