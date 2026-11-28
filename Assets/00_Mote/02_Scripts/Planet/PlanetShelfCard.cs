using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace DoHwa.Planet
{
    public sealed class PlanetShelfCard : MonoBehaviour
    {
        [SerializeField] private Button button;
        [SerializeField] private Image preview;
        [SerializeField] private TMP_Text label;

        public Button Bind(string title, Sprite artwork, UnityAction select)
        {
            label.text = title;
            preview.sprite = artwork;
            button.onClick.AddListener(select);
            return button;
        }
    }
}
