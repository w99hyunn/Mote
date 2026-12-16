using System;
using System.Collections;
using System.Collections.Generic;
using Mote.UI;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Mote.Planet
{
    public sealed class PlanetGuestbookView : MonoBehaviour
    {
        [SerializeField] private TMP_InputField message;
        [SerializeField] private MobileButton send;
        [SerializeField] private TMP_InputField placeMessage;
        [SerializeField] private MobileButton placeSend;
        [SerializeField] private TMP_Text placeHeading;
        [SerializeField] private Image placePreview;
        [SerializeField] private TMP_Text noteList;
        [SerializeField] private Image emptySurface;
        [SerializeField] private GuestbookEntry noteTemplate;
        [SerializeField] private ScrollRect noteScroll;
        [SerializeField] private TMP_Text placeBubbleText;
        [SerializeField] private CanvasGroup placeBubble;
        [SerializeField] private RectTransform menuOverlay, actionMenu, actionPointer;
        [SerializeField] private Button dismissActionMenu, reportAction, deleteAction;
        [SerializeField] private float singleActionHeight = 108f;
        private readonly List<GuestbookEntry> cards = new();
        private const float MenuInset = 16f;
        private const float AnchorGap = 24f;
        private const float PointerInset = 50f;
        private Vector2 fullActionSize;
        private GuestbookEntry menuEntry;
        private string renderedOwner;
        private readonly Vector3[] anchorCorners = new Vector3[4];

        internal string ReadMessage(bool attached) => (attached ? placeMessage : message).text;
        internal void ClearMessage(bool attached) => (attached ? placeMessage : message).text = "";

        internal void ComposeAt(PlanetDecorationCatalog.Decoration decoration, bool samePlace)
        {
            if (!samePlace) placeMessage.text = "";
            placePreview.sprite = decoration.preview;
            placeHeading.text = MoteLocalization.Get("PostGreetingAt", decoration.Name);
            placeMessage.ActivateInputField();
        }

        internal void RefreshSend()
        {
            send.SetAvailable(PlanetApi.Player != null && !string.IsNullOrWhiteSpace(message.text));
            placeSend.SetAvailable(PlanetApi.Player != null && !string.IsNullOrWhiteSpace(placeMessage.text));
        }

        internal void Initialize()
        {
            message.onValueChanged.AddListener(_ => RefreshSend());
            placeMessage.onValueChanged.AddListener(_ => RefreshSend());
            // ScrollRect also notifies when its content bounds change without scrolling.
            noteScroll.onValueChanged.AddListener(_ => RefreshEntryMenuPosition());
        }

        private void OnDisable() => CloseEntryMenu();

        internal bool CloseEntryMenu()
        {
            if (!menuOverlay || !menuOverlay.gameObject.activeSelf) return false;
            var entry = menuEntry;
            menuEntry = null;
            var events = EventSystem.current;
            var selected = events ? events.currentSelectedGameObject : null;
            bool restore = selected && selected.transform.IsChildOf(menuOverlay);
            menuOverlay.gameObject.SetActive(false);
            if (restore)
                events.SetSelectedGameObject(entry && entry.MenuAnchor.gameObject.activeInHierarchy
                    ? entry.MenuAnchor.gameObject : null);
            return true;
        }

        private void Awake()
        {
            fullActionSize = actionMenu.sizeDelta;
            dismissActionMenu.onClick.AddListener(() => CloseEntryMenu());
            reportAction.onClick.AddListener(() => SelectEntryAction(true));
            deleteAction.onClick.AddListener(() => SelectEntryAction(false));
        }

        private void SelectEntryAction(bool report)
        {
            var entry = menuEntry;
            if (!CloseEntryMenu() || !entry) return;
            if (report) entry.SelectReport();
            else entry.SelectDelete();
        }

        private void OpenEntryMenu(GuestbookEntry entry)
        {
            CloseEntryMenu();
            if (!entry.CanReport && !entry.CanDelete) return;
            noteScroll.StopMovement();
            menuEntry = entry;
            UpdateEntryActions(entry);

            if (!PositionEntryMenu(entry)) { menuEntry = null; return; }

            menuOverlay.gameObject.SetActive(true);
            if (EventSystem.current)
                EventSystem.current.SetSelectedGameObject((entry.CanReport ? reportAction : deleteAction).gameObject);
        }

        private void UpdateEntryActions(GuestbookEntry entry)
        {
            reportAction.gameObject.SetActive(entry.CanReport);
            deleteAction.gameObject.SetActive(entry.CanDelete);
            reportAction.navigation = new Navigation { mode = Navigation.Mode.Explicit, selectOnDown = entry.CanDelete ? deleteAction : null };
            deleteAction.navigation = new Navigation { mode = Navigation.Mode.Explicit, selectOnUp = entry.CanReport ? reportAction : null };
        }

        private void RestoreEntryMenu(GuestbookEntry entry)
        {
            if (!menuOverlay.gameObject.activeSelf) return;
            menuEntry = entry;
            if (!entry || (!entry.CanReport && !entry.CanDelete))
            {
                CloseEntryMenu();
                return;
            }

            UpdateEntryActions(entry);
            RefreshEntryMenuPosition();
            var events = EventSystem.current;
            if (events && !events.currentSelectedGameObject)
                events.SetSelectedGameObject((entry.CanReport ? reportAction : deleteAction).gameObject);
        }

        private void RefreshEntryMenuPosition()
        {
            if (menuEntry) PositionEntryMenu(menuEntry);
        }

        private bool PositionEntryMenu(GuestbookEntry entry)
        {
            var sheet = (RectTransform)transform;
            var bounds = sheet.rect;
            float width = Mathf.Min(fullActionSize.x, bounds.width - MenuInset * 2f);
            float height = entry.CanReport && entry.CanDelete ? fullActionSize.y : singleActionHeight;
            if (width <= 0f || bounds.height < height + MenuInset * 2f) return false;

            // Keep the bubble above the scroll mask and align its pointer with the kebab.
            entry.MenuAnchor.GetWorldCorners(anchorCorners);
            var top = sheet.InverseTransformPoint((anchorCorners[1] + anchorCorners[2]) * .5f);
            var bottom = sheet.InverseTransformPoint((anchorCorners[0] + anchorCorners[3]) * .5f);
            float x = Mathf.Clamp(top.x + PointerInset, bounds.xMin + width + MenuInset, bounds.xMax - MenuInset);
            bool fitsAbove = top.y + AnchorGap + height <= bounds.yMax - MenuInset;
            float y = fitsAbove ? top.y + AnchorGap : bottom.y - AnchorGap - height;
            y = Mathf.Clamp(y, bounds.yMin + MenuInset, bounds.yMax - height - MenuInset);
            float edge = fitsAbove ? 0f : 1f;
            actionMenu.pivot = new Vector2(1f, edge);
            actionMenu.sizeDelta = new Vector2(width, height);
            actionMenu.anchoredPosition = new Vector2(x, y + edge * height);
            actionPointer.anchorMin = actionPointer.anchorMax = new Vector2(1f, edge);
            float tipMargin = Mathf.Min(24f, width * .5f);
            actionPointer.anchoredPosition = new Vector2(Mathf.Clamp(top.x - x, -width + tipMargin, -tipMargin), fitsAbove ? 4f : -4f);

            return true;
        }

        internal IEnumerator DisplayBubble(string note, Vector3? direction, PlanetView globe, Func<bool> stillHere)
        {
            if (!direction.HasValue)
            {
                placeBubble.gameObject.SetActive(false);
                while (!globe.AtOverview)
                {
                    if (!stillHere() || !globe.OverviewRequested) yield break;
                    yield return null;
                }
            }
            if (!stillHere()) yield break;
            var rect = (RectTransform)placeBubble.transform;
            var parent = (RectTransform)rect.parent;
            placeBubble.gameObject.SetActive(true);
            placeBubbleText.text = note;
            float limit = Mathf.Min(480f, parent.rect.width * .72f);
            float width = Mathf.Clamp(placeBubbleText.GetPreferredValues(note).x, 56f, limit);
            float height = placeBubbleText.GetPreferredValues(note, width + 1f, float.PositiveInfinity).y;
            rect.sizeDelta = new Vector2(width + 42f, height + 28f);
            float duration = Mathf.Clamp(2.6f + note.Length * .045f, 3f, 6f);
            for (float time = 0; time < duration && stillHere(); time += Time.unscaledDeltaTime)
            {
                bool visible = globe.TryNoteScreenPoint(direction, out var screen);
                RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, screen, null, out var point);
                point.x = Mathf.Clamp(point.x, parent.rect.xMin + rect.rect.width / 2, parent.rect.xMax - rect.rect.width / 2);
                rect.localPosition = point + Vector2.up * 34f;
                float fadeIn = (time - (direction.HasValue ? .18f : 0f)) / .18f;
                placeBubble.alpha = visible ? Mathf.Clamp01(Mathf.Min(fadeIn, (duration - time) / .25f)) : 0f;
                yield return null;
            }
            placeBubble.gameObject.SetActive(false);
        }

        internal void ResetScroll() => noteScroll.verticalNormalizedPosition = 1f;

        private readonly Dictionary<long, RectTransform> noteRows = new();
        internal void FocusNote(long sequence)
        {
            if (noteRows.TryGetValue(sequence, out var row) && row) BottomSheetScrollRect.CenterRow(noteScroll, row);
        }

        internal void Render(PlanetNote[] notes, LocalPost[] pending, string owner,
            Action<string, string> visit, Action<long> delete, Action<LocalPost> retry, Action<PlanetNote> focus,
            PlanetDecorationCatalog catalog, Action<PlanetNote> report, Action older, Action newer)
        {
            // Keep the popup on the same note even when its pooled row moves during a refresh.
            long menuSequence = menuEntry && renderedOwner == owner ? menuEntry.NoteSequence : 0;
            renderedOwner = owner;
            GuestbookEntry refreshedMenuEntry = null;
            noteRows.Clear();
            bool empty = notes.Length == 0 && older == null && newer == null;
            if (emptySurface) emptySurface.enabled = empty;
            noteList.gameObject.SetActive(empty);
            noteScroll.gameObject.SetActive(!empty);
            int next = 0;
            GuestbookEntry Card()
            {
                if (next == cards.Count) cards.Add(Instantiate(noteTemplate, noteScroll.content, false));
                return cards[next++];
            }
            void ShowPage(string key, Action action)
            {
                var card = Card();
                card.BindAction(MoteLocalization.Get(key), action);
                card.gameObject.SetActive(true);
            }
            if (newer != null) ShowPage("NewerGuestbook", newer);
            for (int i = 0; i < notes.Length; i++)
            {
                var post = i < pending.Length ? pending[i] : null;
                string place = string.IsNullOrEmpty(notes[i].place.id) ? null : catalog.NameOf(notes[i].place.kind);
                var card = Card();
                if (notes[i].seq > 0) noteRows[notes[i].seq] = (RectTransform)card.transform;
                card.Bind(notes[i], owner, notes[i].authorHandle, visit, delete, post?.failed == true ? () => retry(post) : null, focus, place, report, OpenEntryMenu);
                if (menuSequence > 0 && card.NoteSequence == menuSequence) refreshedMenuEntry = card;
                card.gameObject.SetActive(true);
            }
            if (older != null) ShowPage("OlderGuestbook", older);
            for (int i = next; i < cards.Count; i++) cards[i].gameObject.SetActive(false);
            RestoreEntryMenu(refreshedMenuEntry);
            RefreshSend();
        }
    }
}
