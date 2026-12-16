using Mote.UI;
using System;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Mote.Planet
{
    public sealed class PlanetSocialView : MonoBehaviour
    {
        [SerializeField] private RectTransform content;
        [SerializeField] private ScrollRect scroll;
        [SerializeField] private TMP_Text status, chatDateDivider, requestToastText;
        [SerializeField] private Button rowTemplate;
        [SerializeField] private PlanetFriendCard friendCard;
        [SerializeField] private PlanetChatBubble messageBubble;
        [SerializeField] private Animation requestToast;
        [SerializeField] private RectTransform blockedListTemplate;
        [SerializeField] private GameObject blockedEmpty, personOptions;
        [SerializeField] private TMP_Text optionsHandle;
        [SerializeField] private Button removeFriend, blockPlayer, reportPlayer;

        internal float StatusFontSize => status.fontSize;
        internal float ScrollPosition
        {
            get => scroll.verticalNormalizedPosition;
            set => scroll.verticalNormalizedPosition = value;
        }

        internal void SetStatus(string text, bool connected)
        {
            status.text = text;
            SetStatusVisible(connected);
        }
        internal void SetStatusVisible(bool connected) =>
            status.transform.parent.gameObject.SetActive(connected && !string.IsNullOrEmpty(status.text));

        internal void LayoutPage(bool chat, bool profile, bool options)
        {
            scroll.StopMovement();
            float anchorY = chat ? 0f : 1f;
            content.anchorMin = new Vector2(0f, anchorY);
            content.anchorMax = new Vector2(1f, anchorY);
            content.pivot = new Vector2(.5f, anchorY);
            content.anchoredPosition = Vector2.zero;
            scroll.gameObject.SetActive(!profile && !options);
            blockedEmpty.SetActive(false);
            personOptions.SetActive(options);
        }

        internal PlanetFriendCard CreateFriendCard() => Instantiate(friendCard, content, false);

        internal void BindPersonOptions(Action remove, Action block, Action report)
        {
            removeFriend.onClick.AddListener(() => remove());
            blockPlayer.onClick.AddListener(() => block());
            reportPlayer.onClick.AddListener(() => report());
        }

        internal void SetPersonOptions(string username, bool canRemove)
        {
            optionsHandle.text = "@" + username;
            removeFriend.gameObject.SetActive(canRemove);
        }

        internal void SetBlockedEmpty(bool empty)
        {
            blockedEmpty.SetActive(empty);
            scroll.gameObject.SetActive(!empty);
        }

        internal RectTransform CreateBlockedList()
        {
            var list = Instantiate(blockedListTemplate, content, false);
            list.gameObject.SetActive(true);
            return list;
        }

        internal void ShowBlockedPlayer(RectTransform list, string username, bool divider, Action unblock)
        {
            var card = Instantiate(friendCard, list, false);
            card.ShowBlocked(username, MoteLocalization.Get("UnblockPlayer"), divider, unblock);
        }

        internal void ClearRows()
        {
            for(int i=content.childCount-1;i>=0;i--)
            {
                var row=content.GetChild(i).gameObject;
                row.SetActive(false);
                row.transform.SetParent(null,false);
                Destroy(row);
            }
        }

        internal void Row(string text,Action click=null)
        {
            var row=Instantiate(rowTemplate,content,false);
            var label=row.GetComponentInChildren<TMP_Text>(true);
            label.richText=false;
            label.text=text;
            float width=Mathf.Max(240,content.rect.width-48);
            row.TryGetComponent<LayoutElement>(out var layout);
            layout.preferredHeight=Mathf.Max(92,label.GetPreferredValues(text,width,Mathf.Infinity).y+28);
            if(click!=null) row.onClick.AddListener(()=>click());
            else row.enabled=false;
            row.gameObject.SetActive(true);
        }

        internal void ShowToast(string text)
        {
            requestToastText.text = text;
            requestToast.Stop();
            requestToast.Play();
        }

        private readonly System.Collections.Generic.Dictionary<long, RectTransform> bubbles = new();
        internal void FocusMessage(long sequence)
        {
            if (bubbles.TryGetValue(sequence, out var row) && row) BottomSheetScrollRect.CenterRow(scroll, row);
        }

        internal void RenderChat(ChatEntry[] entries, LocalPost[] pending, string player, Action<LocalPost> resend,
            Action<string, float[]> openInvitation, Action<string, long> report)
        {
            bubbles.Clear();
            DateTime? lastDate = null;
            void AddMessage(string body, string sender, long sentAt, Action retry, float[] viewpoint, long sequence = 0)
            {
                bool mine = sender == player;
                string time = string.Empty;
                if (sentAt > 0)
                {
                    var localTime = DateTimeOffset.FromUnixTimeMilliseconds(sentAt).LocalDateTime;
                    if (lastDate != localTime.Date)
                    {
                        var divider = Instantiate(chatDateDivider, content, false);
                        divider.text = localTime.ToString(localTime.Year == DateTime.Today.Year
                            ? "MMM d" : "d", MoteLocalization.Culture);
                        lastDate = localTime.Date;
                    }
                    time = localTime.ToString("HH:mm");
                }
                var bubble = Instantiate(messageBubble, content, false);
                if (sequence > 0) bubbles[sequence] = (RectTransform)bubble.transform;
                bubble.Bind(body, mine, time, retry,
                    viewpoint is { Length: 5 } ? () => openInvitation(sender, viewpoint) : null,
                    !mine && sequence > 0 ? () => report(sender, sequence) : null);
            }
            foreach (var entry in entries)
                AddMessage(entry.viewpoint is { Length: 5 } ? MoteLocalization.Get("ConstellationInvite") : entry.text,
                    entry.sender, entry.sentAt, null, entry.viewpoint, entry.seq);
            foreach (var post in pending.OrderBy(post => post.failed))
                AddMessage(post.text, post.sender, post.sentAt, post.failed ? () => resend(post) : (Action)null, post.viewpoint);
        }
    }
}
