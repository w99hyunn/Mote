using System;
using System.Collections;
using System.Collections.Generic;
using Mote.UI;
using TMPro;
using UnityEngine;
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
                card.Bind(notes[i], owner, notes[i].authorHandle, visit, delete, post?.failed == true ? () => retry(post) : null, focus, place, report);
                card.gameObject.SetActive(true);
            }
            if (older != null) ShowPage("OlderGuestbook", older);
            for (int i = next; i < cards.Count; i++) cards[i].gameObject.SetActive(false);
            RefreshSend();
        }
    }
}
