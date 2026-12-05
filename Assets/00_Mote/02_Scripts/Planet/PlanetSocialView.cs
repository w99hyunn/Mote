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

        internal void LayoutPage(bool chat, bool profile)
        {
            scroll.StopMovement();
            float anchorY = chat ? 0f : 1f;
            content.anchorMin = new Vector2(0f, anchorY);
            content.anchorMax = new Vector2(1f, anchorY);
            content.pivot = new Vector2(.5f, anchorY);
            content.anchoredPosition = Vector2.zero;
            scroll.gameObject.SetActive(!profile);
        }

        internal PlanetFriendCard CreateFriendCard() => Instantiate(friendCard, content, false);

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

        internal void RenderChat(ChatEntry[] entries, LocalPost[] pending, string player, Action<LocalPost> resend, Action<string, float[]> openInvitation)
        {
            DateTime? lastDate = null;
            void AddMessage(string body, string sender, long sentAt, Action retry, float[] viewpoint)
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
                Instantiate(messageBubble, content, false).Bind(body, mine, time, retry,
                    viewpoint is { Length: 5 } ? () => openInvitation(sender, viewpoint) : null);
            }
            foreach (var entry in entries)
                AddMessage(entry.text, entry.sender, entry.sentAt, null, entry.viewpoint);
            foreach (var post in pending.OrderBy(post => post.failed))
                AddMessage(post.text, post.sender, post.sentAt, post.failed ? () => resend(post) : (Action)null, post.viewpoint);
        }
    }
}
