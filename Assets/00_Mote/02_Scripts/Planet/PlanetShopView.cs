using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using Mote.UI;

namespace Mote.Planet
{
    public sealed class PlanetShopView : MonoBehaviour
    {
        [SerializeField] private PlanetShopCatalog catalog;
        [SerializeField] private PlanetShop shop;
        [SerializeField] private RectTransform content;
        [SerializeField] private TMP_Text sectionTemplate;
        [SerializeField] private PlanetShopCard cardTemplate;
        private readonly List<PlanetShopCard> cards = new();

        private void Awake()
        {
            foreach (var section in catalog.items.GroupBy(item => item.category))
            {
                var heading = Instantiate(sectionTemplate, content, false);
                heading.text = section.Key;
                heading.gameObject.SetActive(true);
                foreach (var item in section)
                {
                    var card = Instantiate(cardTemplate, content, false);
                    card.Bind(item, shop.Choose);
                    card.gameObject.SetActive(true);
                    cards.Add(card);
                }
            }
        }

        private void OnEnable()
        {
            shop.Changed += Refresh;
            Refresh();
        }

        private void OnDisable() => shop.Changed -= Refresh;

        private void Refresh()
        {
            foreach (var card in cards) shop.Display(card);
        }
    }
}
