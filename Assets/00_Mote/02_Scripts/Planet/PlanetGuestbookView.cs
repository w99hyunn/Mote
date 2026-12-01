using System;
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
        [SerializeField] private TMP_Text noteList;
        [SerializeField] private Image emptySurface;
        [SerializeField] private GuestbookEntry noteTemplate;
        [SerializeField] private ScrollRect noteScroll;
        private readonly List<GuestbookEntry> cards = new();

        internal string Message => message.text;
        internal void ClearMessage() => message.text = string.Empty;

        internal void RefreshSend()
        {
            send.SetAvailable(PlanetApi.Player != null && !string.IsNullOrWhiteSpace(message.text));
        }

        internal void Initialize() => message.onValueChanged.AddListener(_ => RefreshSend());

        internal void ResetScroll() => noteScroll.verticalNormalizedPosition = 1f;

        internal void Render(PlanetNote[] notes, LocalPost[] pending, string owner,
            Action<string> visit, Action<long> delete, Action<LocalPost> retry)
        {
            bool empty = notes.Length == 0;
            if (emptySurface) emptySurface.enabled = empty;
            noteList.gameObject.SetActive(empty);
            noteScroll.gameObject.SetActive(!empty);
            for (int i = 0; i < notes.Length; i++)
            {
                if (i == cards.Count) cards.Add(Instantiate(noteTemplate, noteScroll.content, false));
                var post = i < pending.Length ? pending[i] : null;
                cards[i].Bind(notes[i], owner, visit, delete, post?.failed == true ? () => retry(post) : null);
                cards[i].gameObject.SetActive(true);
            }
            for (int i = notes.Length; i < cards.Count; i++) cards[i].gameObject.SetActive(false);
            RefreshSend();
        }
    }
}
