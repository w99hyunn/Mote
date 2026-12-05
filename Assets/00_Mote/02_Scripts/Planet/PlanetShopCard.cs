using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Mote.Planet
{
    public sealed class PlanetShopCard : MonoBehaviour
    {
        [SerializeField] private Image illustration;
        [SerializeField] private TMP_Text title, description, price;
        [SerializeField] private Button purchase;
        internal PlanetShopCatalog.Item Item { get; private set; }

        internal void Bind(PlanetShopCatalog.Item item, Action<string> choose)
        {
            Item = item;
            illustration.sprite = item.illustration;
            title.text = item.Title;
            description.text = item.Description;
            purchase.onClick.AddListener(() => choose(item.productId));
        }

        internal void Display(string label, bool available, string detail)
        {
            price.text = label;
            title.text = Item.Title;
            description.text = detail ?? Item.Description;
            purchase.interactable = available;
        }
    }
}
