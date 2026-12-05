using Mote.UI;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;

namespace Mote.Planet
{
    public sealed class PlanetShopView : MonoBehaviour
    {
        [SerializeField] private PlanetShopCatalog catalog;
        [SerializeField] private PlanetShop shop;
        [SerializeField] private RectTransform content;
        [SerializeField] private TMP_Text sectionTemplate;
        [SerializeField] private PlanetShopCard cardTemplate;
        private readonly List<(TMP_Text Heading, List<PlanetShopCard> Cards)> sections = new();
        private TMP_Text status;
        private Coroutine visibilityPolling;

        private void Awake()
        {
            status = Instantiate(sectionTemplate, content, false);
            foreach (var section in catalog.items.GroupBy(item => item.category))
            {
                var heading = Instantiate(sectionTemplate, content, false);
                heading.gameObject.SetActive(false);
                var cards = new List<PlanetShopCard>();
                foreach (var item in section)
                {
                    var card = Instantiate(cardTemplate, content, false);
                    card.Bind(item, shop.Choose);
                    card.gameObject.SetActive(false);
                    cards.Add(card);
                }
                sections.Add((heading, cards));
            }
        }

        private void OnEnable()
        {
            shop.Changed += Refresh;
            shop.RefreshVisibility(opening: true);
            if (Application.platform == RuntimePlatform.Android) visibilityPolling = StartCoroutine(PollVisibility());
        }

        private void OnDisable()
        {
            shop.Changed -= Refresh;
            if (visibilityPolling != null) StopCoroutine(visibilityPolling);
            visibilityPolling = null;
        }

        private IEnumerator PollVisibility()
        {
            var interval = new WaitForSecondsRealtime(10);
            while (true)
            {
                yield return interval;
                shop.RefreshVisibility(opening: false);
            }
        }

        private void Refresh()
        {
            bool hasItems = false;
            foreach (var (heading, cards) in sections)
            {
                heading.text = cards[0].Item.Category;
                bool hasVisibleCards = false;
                foreach (var card in cards)
                {
                    bool visible = shop.IsVisible(card.Item.productId);
                    card.gameObject.SetActive(visible);
                    if (visible) shop.Display(card);
                    hasVisibleCards |= visible;
                }
                heading.gameObject.SetActive(hasVisibleCards);
                hasItems |= hasVisibleCards;
            }

            status.text = shop.VisibilityFailed ? MoteLocalization.Get("ShopRetry")
                : shop.VisibilityLoaded ? MoteLocalization.Get("ShopEmpty") : MoteLocalization.Get("ShopLoading");
            status.gameObject.SetActive(!hasItems);
        }
    }
}
