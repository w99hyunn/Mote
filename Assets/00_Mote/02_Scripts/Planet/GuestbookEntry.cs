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
        [SerializeField] private Button visit, delete, retry, report;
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
        private Button more;
        private Action<GuestbookEntry> showActions;
        private bool canDelete;

        internal RectTransform MenuAnchor => (RectTransform)more.transform;
        internal TMP_FontAsset MenuFont => author.font;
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
            delete.gameObject.SetActive(false);
            report.gameObject.SetActive(false);
            if ((canDelete || CanReport) && !more) CreateMenuButton();
            if (more) more.gameObject.SetActive(canDelete || CanReport);
            body.text = note.text;
        }

        private void CreateMenuButton()
        {
            // The existing right-aligned header layout places its last child at the far right.
            var item = new GameObject("Guestbook options", typeof(RectTransform), typeof(Image),
                typeof(Button), typeof(LayoutElement));
            var rect = (RectTransform)item.transform;
            rect.SetParent(delete.transform.parent, false);
            rect.sizeDelta = new Vector2(56f, 56f);
            var layout = item.GetComponent<LayoutElement>();
            layout.minWidth = layout.preferredWidth = 56f;

            var background = item.GetComponent<Image>();
            var style = (Image)delete.targetGraphic;
            background.sprite = style.sprite;
            background.type = style.type;
            background.pixelsPerUnitMultiplier = style.pixelsPerUnitMultiplier;
            background.color = style.color;

            more = item.GetComponent<Button>();
            more.targetGraphic = background;
            more.colors = delete.colors;
            more.onClick.AddListener(() => showActions?.Invoke(this));

            for (int i = -1; i <= 1; i++)
            {
                var dot = new GameObject("Dot", typeof(RectTransform), typeof(Image));
                var dotRect = (RectTransform)dot.transform;
                dotRect.SetParent(rect, false);
                dotRect.sizeDelta = new Vector2(6f, 6f);
                dotRect.anchoredPosition = new Vector2(0f, i * 9f);
                var ink = dot.GetComponent<Image>();
                ink.sprite = style.sprite;
                ink.color = author.color;
                ink.raycastTarget = false;
            }
        }

        internal void BindAction(string label, Action action)
        {
            boundNote = null;
            focusPlace = reportEntry = null;
            openPlanet = null;
            requestDelete = null;
            canDelete = false;
            showActions = null;
            if (more) more.gameObject.SetActive(false);
            resend = null;
            extraAction = action;
            author.text = label;
            body.text = string.Empty;
            visit.gameObject.SetActive(false);
            report.gameObject.SetActive(false);
            delete.gameObject.SetActive(false);
            retry.gameObject.SetActive(false);
        }
    }
}
