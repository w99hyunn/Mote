using System;
using Mote.UI;
using TMPro;
using UnityEngine;

namespace Mote.Planet
{
    public sealed class PlanetGiftController : MonoBehaviour
    {
        [Serializable]
        private sealed class GiftChoice
        {
            public string siteKind, availableText;
            public MobileButton button;
            public TMP_Text detail;
            public GameObject arrow;
        }

        [SerializeField] private PlanetMenu menu;
        [SerializeField] private PlanetView globe;
        [SerializeField] private PlanetDecorationCatalog catalog;
        [SerializeField] private GiftChoice[] choices;

        internal void Refresh()
        {
            if (!menu.IsGiftPanelOpen) return;
            foreach (var choice in choices)
            {
                int slot = FindSlot(choice.siteKind, out bool hasSite);
                bool available = slot >= 0;
                choice.detail.text = available ? MoteLocalization.Get("GiftSiteReady", catalog.NameOf(choice.siteKind)) : hasSite
                    ? MoteLocalization.Get("GiftAlreadyPlaced") : MoteLocalization.Get("GiftSiteMissing", catalog.NameOf(choice.siteKind));
                if (available && menu.CurrentPlanet.items[slot].kind != choice.siteKind)
                    choice.detail.text = catalog.NameOf(menu.CurrentPlanet.items[slot].kind);
                choice.arrow.SetActive(available && !menu.IsBusy);
                choice.button.SetAvailable(available && !menu.IsBusy);
            }
        }

        private int FindSlot(string kind, out bool hasSite)
        {
            var items = menu.CurrentPlanet.items;
            hasSite = false;
            int source = catalog.IndexOf(kind);
            if (source < 0 || !catalog[source].gift) return -1;
            var gift = catalog[source].gift;
            for (int i = 0; i < items.Length; i++)
            {
                int index = catalog.IndexOf(items[i].kind);
                if (index < 0 || catalog[index].gift != gift) continue;
                hasSite = true;
                if (string.IsNullOrEmpty(items[i].giftFrom)) return i;
            }
            return -1;
        }

        internal void Open() => menu.ShowGiftPanel();

        public void Give(int site) => menu.Run(async () =>
        {
            var choice = choices[site];
            int slot = FindSlot(choice.siteKind, out _);
            if (!menu.IsVisiting || slot < 0) return;
            var planet = menu.CurrentPlanet;
            var sender = PlanetApi.Player;
            menu.ClosePanel();
            globe.FocusPlace(planet.items[slot].Direction);
            try
            {
                await PlanetApi.LeaveGift(planet.owner, planet.revision, slot);
            }
            catch
            {
                if (this && menu.CurrentPlanet.owner == planet.owner)
                {
                    try
                    {
                        var latest = await PlanetApi.Read(planet.owner);
                        if (this && menu.CurrentPlanet.owner == planet.owner) menu.ApplyPlanet(latest);
                    }
                    finally
                    {
                        if (this && menu.CurrentPlanet.owner == planet.owner && !menu.HasPanel && !menu.IsTraveling)
                            Open();
                    }
                }
                throw;
            }

            if (!this || menu.CurrentPlanet != planet) return;
            // The gift endpoint sets this slot and increments the supplied revision atomically.
            planet.items[slot].giftFrom = sender;
            planet.revision++;
            menu.ApplyPlanet(planet);
            menu.ShowToast(choice.siteKind == "pond" ? MoteLocalization.Get("LanternGiftPlaced") : MoteLocalization.Get("CloudGiftPlaced"));
        });
    }
}
