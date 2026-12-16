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
        private readonly List<GuestbookEntry> cards = new();
        private const float ActionHeight = 60f;
        private const float MenuPadding = 8f;
        private RectTransform menuOverlay, actionMenu;
        private Button reportAction, deleteAction;
        private TMP_Text reportLabel, deleteLabel;
        private GuestbookEntry menuEntry;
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
            noteScroll.onValueChanged.AddListener(_ => CloseEntryMenu());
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

        private void OpenEntryMenu(GuestbookEntry entry)
        {
            CloseEntryMenu();
            if (!entry.CanReport && !entry.CanDelete) return;
            var sheet = (RectTransform)transform;
            var bounds = sheet.rect;
            float width = Mathf.Min(224f, bounds.width - MenuPadding * 2f);
            float height = MenuPadding * 2f + (entry.CanReport && entry.CanDelete ? 2f : 1f) * ActionHeight;
            if (width <= 0f || bounds.height < height + MenuPadding * 2f) return;

            if (!menuOverlay) CreateEntryMenu();
            noteScroll.StopMovement();
            menuEntry = entry;
            reportAction.gameObject.SetActive(entry.CanReport);
            deleteAction.gameObject.SetActive(entry.CanDelete);
            reportLabel.font = deleteLabel.font = entry.MenuFont;
            reportLabel.text = MoteLocalization.Get("ReportContent");
            deleteLabel.text = MoteLocalization.Get("Delete");
            reportAction.navigation = new Navigation { mode = Navigation.Mode.Explicit, selectOnDown = entry.CanDelete ? deleteAction : null };
            deleteAction.navigation = new Navigation { mode = Navigation.Mode.Explicit, selectOnUp = entry.CanReport ? reportAction : null };
            ((RectTransform)deleteAction.transform).anchoredPosition =
                new Vector2(0f, -MenuPadding - (entry.CanReport ? ActionHeight : 0f));

            // Use the sheet's coordinate space so the ScrollRect mask cannot clip the menu.
            entry.MenuAnchor.GetWorldCorners(anchorCorners);
            var below = sheet.InverseTransformPoint(anchorCorners[3]);
            var above = sheet.InverseTransformPoint(anchorCorners[2]);
            float x = Mathf.Clamp(below.x, bounds.xMin + width + MenuPadding, bounds.xMax - MenuPadding);
            float y = below.y - MenuPadding;
            if (y - height < bounds.yMin + MenuPadding) y = above.y + MenuPadding + height;
            actionMenu.anchoredPosition = new Vector2(x, Mathf.Clamp(y, bounds.yMin + height + MenuPadding, bounds.yMax - MenuPadding));
            actionMenu.sizeDelta = new Vector2(width, height);
            menuOverlay.SetAsLastSibling();
            menuOverlay.gameObject.SetActive(true);
            if (EventSystem.current)
                EventSystem.current.SetSelectedGameObject((entry.CanReport ? reportAction : deleteAction).gameObject);
        }

        private void CreateEntryMenu()
        {
            var overlay = new GameObject("Guestbook action overlay", typeof(RectTransform), typeof(Image), typeof(Button));
            menuOverlay = (RectTransform)overlay.transform;
            menuOverlay.SetParent(transform, false);
            menuOverlay.anchorMin = Vector2.zero;
            menuOverlay.anchorMax = Vector2.one;
            menuOverlay.offsetMin = menuOverlay.offsetMax = Vector2.zero;
            overlay.GetComponent<Image>().color = Color.clear;
            var dismiss = overlay.GetComponent<Button>();
            dismiss.transition = Selectable.Transition.None;
            dismiss.navigation = new Navigation { mode = Navigation.Mode.None };
            dismiss.onClick.AddListener(() => CloseEntryMenu());

            var panel = new GameObject("Guestbook actions", typeof(RectTransform), typeof(Image));
            actionMenu = (RectTransform)panel.transform;
            actionMenu.SetParent(menuOverlay, false);
            actionMenu.anchorMin = actionMenu.anchorMax = ((RectTransform)transform).pivot;
            actionMenu.pivot = Vector2.one;
            var image = panel.GetComponent<Image>();
            var card = noteTemplate.GetComponent<Image>();
            image.sprite = card.sprite;
            image.type = card.type;
            image.pixelsPerUnitMultiplier = card.pixelsPerUnitMultiplier;
            image.color = new Color32(230, 227, 212, 255);
            reportAction = CreateEntryAction("Report", new Color32(54, 57, 48, 255), true, out reportLabel);
            deleteAction = CreateEntryAction("Delete", new Color32(150, 53, 49, 255), false, out deleteLabel);
            menuOverlay.gameObject.SetActive(false);
        }

        private Button CreateEntryAction(string name, Color ink, bool report, out TMP_Text label)
        {
            var option = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
            var rect = (RectTransform)option.transform;
            rect.SetParent(actionMenu, false);
            rect.anchorMin = Vector2.up;
            rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(.5f, 1f);
            rect.anchoredPosition = new Vector2(0f, -MenuPadding);
            rect.sizeDelta = new Vector2(-MenuPadding * 2f, ActionHeight);
            var button = option.GetComponent<Button>();
            button.targetGraphic = option.GetComponent<Image>();
            var colors = button.colors;
            colors.normalColor = new Color32(247, 244, 232, 255);
            colors.highlightedColor = colors.selectedColor = new Color32(237, 235, 218, 255);
            colors.pressedColor = new Color32(219, 222, 203, 255);
            button.colors = colors;
            button.onClick.AddListener(() =>
            {
                var entry = menuEntry;
                if (!CloseEntryMenu() || !entry) return;
                if (report) entry.SelectReport();
                else entry.SelectDelete();
            });

            var text = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
            var textRect = (RectTransform)text.transform;
            textRect.SetParent(rect, false);
            textRect.anchorMin = Vector2.zero;
            textRect.anchorMax = Vector2.one;
            textRect.offsetMin = new Vector2(12f, 0f);
            textRect.offsetMax = new Vector2(-12f, 0f);
            label = text.GetComponent<TextMeshProUGUI>();
            label.alignment = TextAlignmentOptions.Center;
            label.color = ink;
            label.enableAutoSizing = true;
            label.fontSizeMin = 20f;
            label.fontSizeMax = 30f;
            label.raycastTarget = false;
            return button;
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
            CloseEntryMenu();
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
                card.gameObject.SetActive(true);
            }
            if (older != null) ShowPage("OlderGuestbook", older);
            for (int i = next; i < cards.Count; i++) cards[i].gameObject.SetActive(false);
            RefreshSend();
        }
    }
}
