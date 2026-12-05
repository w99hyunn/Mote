using TMPro;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.UI;

namespace Mote.UI
{
    internal sealed class LanguageOptionRow : MonoBehaviour
    {
        [SerializeField] private Button button;
        [SerializeField] private TMP_Text label;
        [SerializeField] private GameObject selectedMark;
        private Locale locale;

        internal void Bind(Locale option)
        {
            locale = option;
            label.text = option.LocaleName;
            var font = option.Metadata.GetMetadata<LanguageNameFont>()?.Font;
            if (font) label.font = font;
            button.onClick.AddListener(() => MoteLocalization.SetLanguage(locale));
        }

        internal void UpdateSelection(Locale selected) => selectedMark.SetActive(locale == selected);
    }
}
