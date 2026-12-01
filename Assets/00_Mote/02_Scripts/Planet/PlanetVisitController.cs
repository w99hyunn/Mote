using System;
using System.Threading.Tasks;
using DoHwa.UI;
using UnityEngine;
using UnityEngine.UI;

namespace DoHwa.Planet
{
    public sealed class PlanetVisitController : MonoBehaviour
    {
        [SerializeField] private PlanetMenu menu;
        [SerializeField] private PlanetSocial social;
        [SerializeField] private PlanetTravel travel;
        [SerializeField] private PlanetVisitView view;
        [SerializeField] private PlanetGuestbookController guestbook;
        private string myHandle;

        private void Awake() => view.Initialize(_ => Refresh());

        internal void Refresh() => view.Refresh(menu.IsBusy, menu.IsVisiting, !string.IsNullOrEmpty(myHandle));
        internal void ClearVisitedHandle() => travel.ClearVisitedHandle();
        public async void Open()
        {
            if (menu.IsTraveling) return;
            view.ResetEntry();
            myHandle = PlanetApi.MyProfile is { } identity ? "@" + identity.handle : null;
            view.ShowAddress(myHandle ?? (PlanetApi.Player == null ? "로그인 후 확인할 수 있어요" : ""));
            menu.ShowVisitPanel();
            if (PlanetApi.Player == null || myHandle != null) return;
            try
            {
                var profile = JsonUtility.FromJson<SocialProfile>(await PlanetApi.Send("social/me", "GET"));
                if (!this || !menu.IsVisitPanelOpen || profile.playerId != PlanetApi.Player) return;
                myHandle = "@" + profile.handle;
                view.ShowAddress(myHandle);
            }
            catch (InvalidOperationException error)
            {
                if (this && menu.IsVisitPanelOpen) view.ShowAddress(error.Message);
            }
            if (this) Refresh();
        }

        public void Copy()
        {
            if (string.IsNullOrEmpty(myHandle)) return;
            GUIUtility.systemCopyBuffer = myHandle;
            view.ShowCopied();
        }

        public void Travel()
        {
            var value = view.Destination.Trim();
            if (value.Length == 0 || value == "@") return;
            Load(value.Length <= 24 && !value.StartsWith("@") ? "@" + value : value, null, view.TravelButton);
        }

        public void ReturnHome() => Load(PlanetApi.Player, null, view.HomeButton);

        internal void Load(string id, string handle = null, Button source = null) => menu.Run(async () =>
        {
            menu.ClosePanel();
            MobileButton.SetWorking(source, true);
            try
            {
                await travel.PlayAsync(() => ReadDestination(id, handle), planet =>
                {
                    menu.ApplyPlanet(planet);
                    guestbook.ClearMessage();
                    view.ClearDestination();
                });
            }
            finally
            {
                if (source) MobileButton.SetWorking(source, false);
            }
        });

        private async Task<(PlanetData planet, string handle)> ReadDestination(string id, string handle)
        {
            if(id.StartsWith("@"))
            {
                var matches=await PlanetApi.Search(id);
                var target=Array.Find(matches,p=>string.Equals("@"+p.handle,id,StringComparison.OrdinalIgnoreCase));
                if(target==null)throw new InvalidOperationException("해당 아이디를 찾을 수 없어요.");
                id=target.playerId;
                handle=target.handle;
            }
            var planet = PlanetApi.Read(id);
            if (id != PlanetApi.Player && string.IsNullOrEmpty(handle))
                await Task.WhenAll(planet, Resolve());

            return (await planet, handle);

            async Task Resolve()
            {
                try { handle = await social.ResolveHandle(id); }
                catch (Exception e) { Debug.LogWarning("Planet handle lookup: " + e.GetType().Name); }
            }
        }
    }
}
