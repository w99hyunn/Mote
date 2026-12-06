using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;

namespace Mote.UI
{
    public sealed class LanguageDropdown : TMP_Dropdown
    {
        [SerializeField] private Animation pressFeedback;
        private SelectablePressMotion pressMotion;
        private readonly List<Locale> locales = new();
        private TMP_FontAsset captionFont;
        private TMP_FontAsset itemFont;
        private int nextItem;

        protected override void Awake()
        {
            base.Awake();
            pressMotion.Initialize(pressFeedback);
            captionFont = captionText.font;
            itemFont = itemText.font;
            locales.AddRange(LocalizationSettings.AvailableLocales.Locales);
            locales.Sort();
            options.Clear();
            AddOptions(locales.ConvertAll(locale => locale.LocaleName));
        }

        protected override void OnEnable()
        {
            base.OnEnable();
            LocalizationSettings.SelectedLocaleChanged += UpdateSelection;
            onValueChanged.AddListener(SelectLanguage);
            UpdateSelection(LocalizationSettings.SelectedLocale);
        }

        protected override void OnDisable()
        {
            onValueChanged.RemoveListener(SelectLanguage);
            LocalizationSettings.SelectedLocaleChanged -= UpdateSelection;
            base.OnDisable();
            pressMotion.Reset();
        }

        protected override void DoStateTransition(SelectionState state, bool instant)
        {
            base.DoStateTransition(state, instant);
            pressMotion.Apply(state == SelectionState.Pressed, state == SelectionState.Disabled);
        }

        protected override GameObject CreateDropdownList(GameObject listTemplate)
        {
            nextItem = 0;
            return base.CreateDropdownList(listTemplate);
        }

        protected override DropdownItem CreateItem(DropdownItem itemTemplate)
        {
            var item = base.CreateItem(itemTemplate);
            item.text.font = NameFont(locales[nextItem++], itemFont);
            return item;
        }

        private void UpdateSelection(Locale locale)
        {
            int index = locales.IndexOf(locale);
            if (index < 0) return;
            captionText.font = NameFont(locale, captionFont);
            SetValueWithoutNotify(index);
        }

        private void SelectLanguage(int index)
        {
            var locale = locales[index];
            UpdateSelection(locale);
            MoteLocalization.SetLanguage(locale);
        }

        private static TMP_FontAsset NameFont(Locale locale, TMP_FontAsset original)
        {
            var font = locale.Metadata.GetMetadata<LanguageNameFont>()?.Font;
            return font ? font : original;
        }
    }
}
