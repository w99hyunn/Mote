using System;
using System.Collections.Generic;
using System.Linq;
using Mote.UI;
using UnityEngine;

namespace Mote.Planet
{
    public sealed class PlanetGuestbookController : MonoBehaviour
    {
        [SerializeField] private PlanetMenu menu;
        [SerializeField] private PlanetGuestbookView view;
        [SerializeField] private PlanetView globe;
        [SerializeField] private PlanetDecorationCatalog catalog;
        private readonly PlanetGuestbookModel model = new();
        private PlanetItem writingAt;
        private Coroutine showingPlace;
        private PlanetNote[] pastNotes;
        private readonly Stack<long> pastCursors = new();
        private bool noOlderPage;

        private void Awake() => view.Initialize();
        internal void Refresh() => view.RefreshSend();
        internal bool CloseEntryMenu() => view.CloseEntryMenu();
        internal void ClearMessage()
        {
            writingAt = default;
            view.ClearMessage(false);
            view.ClearMessage(true);
        }

        public void Open() => OpenNotification(0);

        internal void OpenNotification(long sequence)
        {
            if (menu.IsTraveling) return;
            pastNotes = null;
            pastCursors.Clear();
            noOlderPage = false;
            DisplayNotes();
            view.ResetScroll();
            menu.ShowGuestbook();
            var owner=menu.CurrentPlanet.owner ?? PlanetApi.Player;
            if (!string.IsNullOrEmpty(owner)) RefreshNotes(owner, sequence);
        }

        internal void OpenAt(PlanetItem place, int slot)
        {
            int index = catalog.IndexOf(place.kind);
            if (menu.IsTraveling || index < 0) return;
            bool samePlace = writingAt.id == place.id;
            writingAt = place;
            menu.ShowPlaceComposer(slot);
            view.ComposeAt(catalog[index], samePlace);
        }

        private async void RefreshNotes(string owner, long sequence = 0)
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
                if (!menu.IsGuestbookOpen) return;
                DisplayNotes();
                if (sequence == 0 || pastNotes != null) return;
                if (latest.notes.Length == 30 && latest.notes.Last().seq > sequence)
                {
                    var older = await PlanetApi.ReadNotes(owner, sequence + 1);
                    if (!this || read != model.ReadVersion || !menu.IsGuestbookOpen || PlanetApi.Player != player ||
                        menu.CurrentPlanet.owner != owner || pastNotes != null || !older.Any(n => n.seq == sequence)) return;
                    pastCursors.Push(sequence + 1);
                    pastNotes = older;
                    DisplayNotes();
                }
                await Awaitable.NextFrameAsync(destroyCancellationToken);
                if (this && read == model.ReadVersion && menu.IsGuestbookOpen) view.FocusNote(sequence);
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
            var page = pastNotes ?? planet.notes;
            Action older = !noOlderPage && page.Length == 30 ? () => ReadPastPage(page.Last().seq, true) : null;
            Action newer = pastCursors.Count > 0 ? () => ReadPastPage(0, false) : null;
            view.Render(pastNotes?.Where(note => note.seq != model.Deleting).ToArray() ?? notes,
                pastNotes == null ? pending : Array.Empty<LocalPost>(), planet.owner ?? PlanetApi.Player,
                ConfirmVisit, ConfirmDeleteNote, SendLocalNote, FocusPlace, catalog, ReportNote, older, newer);
        }

        private void ReadPastPage(long before, bool older) => menu.Run(async () =>
        {
            string owner = menu.CurrentPlanet.owner;
            if (owner == null) return;
            if (!older)
            {
                var previous = pastCursors.ToArray();
                before = previous.Length > 1 ? previous[1] : 0;
            }
            var result = before == 0 ? null : await PlanetApi.ReadNotes(owner, before);
            if (!this || !menu.IsGuestbookOpen || menu.CurrentPlanet.owner != owner) return;
            if (older && result.Length == 0)
            {
                noOlderPage = true;
                DisplayNotes();
                return;
            }
            if (older) pastCursors.Push(before);
            else pastCursors.Pop();
            noOlderPage = false;
            pastNotes = result;
            DisplayNotes();
            view.ResetScroll();
        });

        private void ReportNote(PlanetNote note)
        {
            SystemUI.Report(MoteLocalization.Get("ReportContent"),
                reason => PlanetApi.Report(note.author, "note", note.seq, reason));
        }

        private void ConfirmVisit(string id, string handle)
        {
            SystemUI.Confirm(MoteLocalization.Get("VisitPlanet"), MoteLocalization.Get("VisitHandle", handle), MoteLocalization.Get("VisitAction"),
                () => menu.VisitFromGuestbook(id, handle));
        }

        private void FocusPlace(PlanetNote note)
        {
            if (!menu.IsGuestbookOpen || menu.IsTraveling) return;
            menu.ClosePanel();
            ShowBubble(note.text, note.place, menu.CurrentPlanet.owner);
        }

        private void ShowBubble(string text, PlanetItem place, string owner)
        {
            var items = menu.CurrentPlanet.items;
            int slot = string.IsNullOrEmpty(place.id) ? -1 : Array.FindIndex(items, item => item.id == place.id);
            if (slot >= 0) place = items[slot];
            Vector3? direction = place.Direction.sqrMagnitude > .0001f ? place.Direction.normalized : (Vector3?)null;
            if (slot >= 0) globe.FocusDecoration(slot, false);
            else if (direction.HasValue) globe.FocusPlace(direction.Value);
            else globe.ZoomToOverview();
            DisplayAt(text, direction, owner);
        }

        internal void DisplayAt(string text, Vector3? direction, string owner)
        {
            if (showingPlace != null) StopCoroutine(showingPlace);
            showingPlace = StartCoroutine(view.DisplayBubble(text, direction, globe, () =>
                menu.CurrentPlanet.owner == owner && !menu.HasPanel && !menu.IsTraveling && !SystemUI.PopupCapturesInput));
        }

        private void ConfirmDeleteNote(long seq)
        {
            string owner = menu.CurrentPlanet.owner;
            if (menu.IsBusy || owner == null || owner != PlanetApi.Player || seq <= 0) return;
            SystemUI.Confirm(MoteLocalization.Get("DeleteGuestbook"), MoteLocalization.Get("DeleteEntryQuestion"), MoteLocalization.Get("Delete"), () => menu.Run(async () =>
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
                if (pastNotes != null)
                {
                    var page = await PlanetApi.ReadNotes(owner, pastCursors.Peek());
                    if (!this || owner != menu.CurrentPlanet.owner || pastNotes == null) return;
                    pastNotes = page;
                }
                else menu.CurrentPlanet.notes = menu.CurrentPlanet.notes.Where(note => note.seq != seq).ToArray();
                DisplayNotes();
                RefreshNotes(owner);
            }));
        }

        public void SendNote()
        {
            bool attached = menu.IsPlaceComposerOpen;
            if (!attached && !menu.IsGuestbookOpen) return;
            string text=view.ReadMessage(attached).Trim();
            string sender=PlanetApi.Player;
            if(text.Length==0 || sender==null)return;
            var post=model.Outbox.Add(sender,menu.CurrentPlanet.owner ?? sender,text,attached ? writingAt : default);
            view.ClearMessage(attached);
            SendLocalNote(post);
            if (attached)
            {
                menu.ClosePanel();
                ShowBubble(text, writingAt, post.target);
                writingAt = default;
                return;
            }
            Canvas.ForceUpdateCanvases();
            view.ResetScroll();
        }

        private async void SendLocalNote(LocalPost post)
        {
            var sending=model.Outbox.Send(post,p=>
            {
                if(p.sender!=PlanetApi.Player)throw new InvalidOperationException();
                return PlanetApi.Write(p.target,p.id,p.text,p.place.id);
            });
            if (menu.IsGuestbookOpen) DisplayNotes();
            await sending;
            if(!this || post.sender!=PlanetApi.Player || (menu.CurrentPlanet.owner ?? post.sender)!=post.target)return;
            if(menu.IsGuestbookOpen) DisplayNotes();
            else if (post.failed && !string.IsNullOrEmpty(post.place.id)) menu.ShowToast(MoteLocalization.Get("GreetingFailed"));
            if(!post.failed) RefreshNotes(post.target);
        }
    }
}
