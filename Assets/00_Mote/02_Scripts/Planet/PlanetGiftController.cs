using System;
using DoHwa.UI;
using TMPro;
using UnityEngine;

namespace DoHwa.Planet
{
    public sealed class PlanetGiftController : MonoBehaviour
    {
        [SerializeField] private PlanetMenu menu;
        [SerializeField] private PlanetView globe;
        [SerializeField] private PlanetDecorationCatalog catalog;
        [SerializeField] private TMP_Text giftHint;
        [SerializeField] private MobileButton[] giftChoices;

        internal void Refresh()
        {
            for (int i = 0; i < giftChoices.Length; i++)
                giftChoices[i].SetAvailable(!menu.IsBusy && OpenSlot(i) >= 0);
        }

        private int OpenSlot(int site) => Array.FindIndex(menu.CurrentPlanet.items, i=>i.kind==catalog[6+site].kind && string.IsNullOrEmpty(i.giftFrom));
        internal void Open()
        {
            giftHint.text = OpenSlot(0)>=0 || OpenSlot(1)>=0 ? "열매를 놓을 자리를 골라 주세요." : "지금은 비어 있는 선물 자리가 없어요.";
            menu.ShowGiftPanel();
        }
        public void Give(int site) => menu.Run(async () =>
        {
            int slot = OpenSlot(site);
            if (!menu.IsVisiting || slot < 0) return;
            var targetDirection = menu.CurrentPlanet.items[slot].Direction;
            giftHint.text = site == 0 ? "연못에 선물하는 중" : "언덕에 선물하는 중";
            MobileButton.SetWorking(giftChoices[site], true);
            try { await PlanetApi.LeaveGift(menu.CurrentPlanet.owner, menu.CurrentPlanet.revision, slot); }
            finally
            {
                try
                {
                    if (this) { var updated = await PlanetApi.Read(menu.CurrentPlanet.owner); if (this) menu.ApplyPlanet(updated); }
                }
                finally
                {
                    if (this)
                    {
                        MobileButton.SetWorking(giftChoices[site], false);
                        if (menu.IsGiftPanelOpen) Open();
                    }
                }
            }
            if (!this) return;
            globe.Face(targetDirection);
            menu.ClosePanel();
            SystemUI.ShowNotice("열매 선물", site==0 ? "연못에 사과등이 떠올랐어요." : "언덕에 사과 구름이 피어났어요.");
        });
    }
}
