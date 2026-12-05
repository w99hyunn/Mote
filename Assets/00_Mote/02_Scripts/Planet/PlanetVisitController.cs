using System;
using System.Threading.Tasks;
using Mote.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Mote.Planet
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

        private void RefreshFavorite()
        {
            var favorites = PlanetApi.Favorites;
            bool available = favorites?.HasSnapshot == true && !menu.IsTraveling && menu.IsVisiting && !string.IsNullOrEmpty(travel.VisitedHandle);
            travel.SetFavorite(available, available && favorites.Contains(menu.CurrentPlanet.owner));
            if (menu.IsVisitPanelOpen && favorites != null)
                view.ShowFavorites(favorites.Planets, menu.CurrentPlanet.owner, VisitFavorite, false);
        }

        private async Task ReloadFavorites()
        {
            var favorites = PlanetApi.Favorites;
            if (favorites == null) return;
            try
            {
                await favorites.Reload();
                if (this && favorites == PlanetApi.Favorites) RefreshFavorite();
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { Debug.LogWarning("즐겨찾기 동기화 실패: " + error.GetType().Name); }
        }

        private void OnApplicationFocus(bool focused)
        {
            if (focused && (menu.IsVisitPanelOpen || menu.IsVisiting)) _ = ReloadFavorites();
        }

        public void ToggleFavorite()
        {
            var favorites = PlanetApi.Favorites;
            string handle = travel.VisitedHandle;
            if (favorites?.HasSnapshot != true || !menu.IsVisiting || menu.IsTraveling ||
                SystemUI.PopupCapturesInput || string.IsNullOrEmpty(handle)) return;

            string owner = menu.CurrentPlanet.owner;
            if (favorites.Contains(owner))
            {
                SystemUI.Confirm(MoteLocalization.Get("RemoveFavorite"), MoteLocalization.Get("RemoveFavoriteQuestion", handle), MoteLocalization.Get("Unfavorite"), () =>
                {
                    if (this && PlanetApi.Favorites == favorites && !menu.IsTraveling && menu.CurrentPlanet.owner == owner)
                        ChangeFavorite(favorites, owner, handle, false);
                });
                return;
            }
            ChangeFavorite(favorites, owner, handle, true);
        }

        private async void ChangeFavorite(PlanetFavorites favorites, string owner, string handle, bool selected)
        {
            if (favorites.Contains(owner) == selected) return;
            try
            {
                var save = favorites.Set(owner, handle, selected);
                RefreshFavorite();
                if (selected) travel.PlayFavoriteFlight();
                await save;
            }
            catch (OperationCanceledException) { }
            catch (Exception)
            {
                if (!this || favorites != PlanetApi.Favorites) return;
                social.ShowToast(selected ? MoteLocalization.Get("AddFavoriteFailed") : MoteLocalization.Get("RemoveFavoriteFailed"));
                _ = ReloadFavorites();
            }
            finally
            {
                if (this && favorites == PlanetApi.Favorites) RefreshFavorite();
            }
        }

        private void VisitFavorite(string id, Button source)
        {
            if (id == menu.CurrentPlanet.owner || menu.IsTraveling) return;
            Load(id, source: source);
        }

        public async void Open()
        {
            if (menu.IsTraveling) return;
            view.ResetEntry();
            myHandle = PlanetApi.MyProfile is { } identity ? "@" + identity.handle : null;
            view.ShowAddress(myHandle ?? (PlanetApi.Player == null ? MoteLocalization.Get("AddressAfterLogin") : ""));
            menu.ShowVisitPanel();
            view.ShowFavorites(PlanetApi.Favorites?.Planets ?? Array.Empty<PlanetFavorite>(), menu.CurrentPlanet.owner, VisitFavorite);
            _ = ReloadFavorites();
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

        internal void Load(string id, string handle = null, Button source = null, float[] viewpoint = null) => menu.Run(async () =>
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
                }, viewpoint);
            }
            finally
            {
                if (this)
                {
                    RefreshFavorite();
                    if (PlanetApi.Favorites is { HasSnapshot: false }) _ = ReloadFavorites();
                }
                if (source) MobileButton.SetWorking(source, false);
            }
        });

        private async Task<(PlanetData planet, string handle)> ReadDestination(string id, string handle)
        {
            if(id.StartsWith("@"))
            {
                var matches=await PlanetApi.Search(id);
                var target=Array.Find(matches,p=>string.Equals("@"+p.handle,id,StringComparison.OrdinalIgnoreCase));
                if(target==null)throw new InvalidOperationException(MoteLocalization.Get("HandleNotFound"));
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
