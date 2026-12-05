using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.Localization;
using UnityEngine.Localization.Components;
using UnityEngine.UI;

namespace Mote.Planet
{
    public sealed class PlanetShelfCard : MonoBehaviour
    {
        [SerializeField] private Button button;
        [SerializeField] private Image preview;
        [SerializeField] private TMP_Text label;
        [SerializeField] private LocalizeStringEvent localizedLabel;

        public Button Bind(string title, LocalizedString titleReference, Sprite artwork, UnityAction select)
        {
            label.text = title;
            localizedLabel.StringReference = titleReference ?? new LocalizedString();
            preview.sprite = artwork;
            button.onClick.AddListener(select);
            return button;
        }
    }
}
