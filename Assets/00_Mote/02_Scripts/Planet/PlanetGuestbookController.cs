using System;
using System.Linq;
using DoHwa.UI;
using UnityEngine;

namespace DoHwa.Planet
{
    public sealed class PlanetGuestbookController : MonoBehaviour
    {
        [SerializeField] private PlanetMenu menu;
        [SerializeField] private PlanetGuestbookView view;
        private readonly PlanetGuestbookModel model = new();

        private void Awake() => view.Initialize();
        internal void Refresh() => view.RefreshSend();
        internal void ClearMessage() => view.ClearMessage();

        public void Open()
        {
            if (menu.IsTraveling) return;
            DisplayNotes();
            view.ResetScroll();
            menu.ShowGuestbook();
            var owner=menu.CurrentPlanet.owner ?? PlanetApi.Player;
            if (!string.IsNullOrEmpty(owner)) RefreshNotes(owner);
        }

        private async void RefreshNotes(string owner)
        {
            int read=++model.ReadVersion;
            string player=PlanetApi.Player;
            var accepted=model.Outbox.Accepted(player,owner);
            try
            {
                var latest=await PlanetApi.Read(owner);
                if (!this || read!=model.ReadVersion || PlanetApi.Player!=player || (menu.CurrentPlanet.owner ?? player)!=owner) return;
                model.Outbox.Reconcile(player,owner,latest.notes.Where(n=>n.author==player).Select(n=>n.id),accepted);
                if(string.IsNullOrEmpty(menu.CurrentPlanet.owner)) menu.ApplyPlanet(latest);
                else menu.CurrentPlanet.notes=latest.notes;
                if(menu.IsGuestbookOpen) DisplayNotes();
            }
            catch(Exception e)
            {
                if(this && read==model.ReadVersion && menu.IsGuestbookOpen) Debug.LogWarning("Guestbook refresh: "+e.GetType().Name);
            }
        }
        private void DisplayNotes()
        {
            var planet = menu.CurrentPlanet;
            var (notes, pending) = model.ReadVisibleNotes(planet);
            view.Render(notes, pending, planet.owner ?? PlanetApi.Player, menu.VisitFromGuestbook, ConfirmDeleteNote, SendLocalNote);
        }

        private void ConfirmDeleteNote(long seq)
        {
            string owner = menu.CurrentPlanet.owner;
            if (menu.IsBusy || owner == null || owner != PlanetApi.Player || seq <= 0) return;
            SystemUI.Confirm("방명록 삭제", "이 글을 삭제할까요?", "삭제", () => menu.Run(async () =>
            {
                if (owner != PlanetApi.Player || owner != menu.CurrentPlanet.owner) return;
                model.Deleting = seq;
                DisplayNotes();
                try { await PlanetApi.DeleteNote(seq); }
                finally
                {
                    model.Deleting = 0;
                    if (this && menu.IsGuestbookOpen) DisplayNotes();
                }
                if (!this || owner != menu.CurrentPlanet.owner) return;
                menu.CurrentPlanet.notes = menu.CurrentPlanet.notes.Where(note => note.seq != seq).ToArray();
                DisplayNotes();
                RefreshNotes(owner);
            }));
        }

        public void SendNote()
        {
            string text=view.Message.Trim();
            string sender=PlanetApi.Player;
            if(text.Length==0 || sender==null)return;
            var post=model.Outbox.Add(sender,menu.CurrentPlanet.owner ?? sender,text);
            view.ClearMessage();
            SendLocalNote(post);
            Canvas.ForceUpdateCanvases();
            view.ResetScroll();
        }

        private async void SendLocalNote(LocalPost post)
        {
            var sending=model.Outbox.Send(post,p=>
            {
                if(p.sender!=PlanetApi.Player)throw new InvalidOperationException();
                return PlanetApi.Write(p.target,p.id,p.text);
            });
            DisplayNotes();
            await sending;
            if(!this || post.sender!=PlanetApi.Player || (menu.CurrentPlanet.owner ?? post.sender)!=post.target)return;
            if(menu.IsGuestbookOpen) DisplayNotes();
            if(!post.failed) RefreshNotes(post.target);
        }
    }
}
