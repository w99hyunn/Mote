using Mote.UI;
using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Mote.Planet
{
    public sealed class GuestbookEntry : MonoBehaviour
    {
        [SerializeField] private TMP_Text author, body, visitLabel;
        [SerializeField] private Button visit, more, retry;
        [SerializeField] private Button placeButton;
        private PlanetNote boundNote;
        private Action<PlanetNote> focusPlace;
        private Action resend;
        private long sequence;
        private Action<long> requestDelete;
        private string writer;
        private string authorHandle;
        private Action<string, string> openPlanet;
        private Action extraAction;
        private Action<PlanetNote> reportEntry;
        private Action<GuestbookEntry> showActions;
        private bool canDelete;

        internal RectTransform MenuAnchor => (RectTransform)more.transform;
        internal long NoteSequence => sequence;
        internal bool CanReport => reportEntry != null;
        internal bool CanDelete => canDelete;
        internal void SelectReport() => reportEntry?.Invoke(boundNote);
        internal void SelectDelete()
        {
            if (canDelete) requestDelete?.Invoke(sequence);
        }

        private void Awake()
        {
            placeButton.onClick.AddListener(() =>
            {
                if (extraAction != null) extraAction();
                else focusPlace?.Invoke(boundNote);
            });
            retry.onClick.AddListener(() => resend?.Invoke());
            visit.onClick.AddListener(() => openPlanet?.Invoke(writer, authorHandle));
            more.onClick.AddListener(() => showActions?.Invoke(this));
        }

        internal void Bind(PlanetNote note, string owner, string handle, Action<string, string> open, Action<long> remove, Action retrySend,
            Action<PlanetNote> focus, string placeName, Action<PlanetNote> flag, Action<GuestbookEntry> showMenu)
        {
            extraAction = null;
            boundNote = note;
            focusPlace = focus;
            resend=retrySend;
            retry.gameObject.SetActive(resend!=null);
            sequence = note.seq;
            requestDelete = remove;
            canDelete = sequence > 0 && owner != null && owner == PlanetApi.Player;
            writer = note.author;
            openPlanet = open;
            bool mine = writer == PlanetApi.Player;
            authorHandle = handle;
            author.text = placeName != null ? MoteLocalization.Get("GreetingAt", placeName)
                : mine ? MoteLocalization.Get("OwnGreeting") : writer == owner ? MoteLocalization.Get("OwnerGreeting") : MoteLocalization.Get("VisitorGreeting");
            bool canVisit = !string.IsNullOrEmpty(handle) && !mine && writer != owner;
            visitLabel.text = canVisit ? "@" + handle : string.Empty;
            visit.gameObject.SetActive(canVisit);
            reportEntry = sequence > 0 && !mine && !string.IsNullOrEmpty(writer) ? flag : null;
            showActions = showMenu;
            more.gameObject.SetActive(canDelete || CanReport);
            body.text = note.text;
        }

        internal void BindAction(string label, Action action)
        {
            boundNote = null;
            sequence = 0;
            focusPlace = reportEntry = null;
            openPlanet = null;
            requestDelete = null;
            canDelete = false;
            showActions = null;
            more.gameObject.SetActive(false);
            resend = null;
            extraAction = action;
            author.text = label;
            body.text = string.Empty;
            visit.gameObject.SetActive(false);
            retry.gameObject.SetActive(false);
        }
    }
}
