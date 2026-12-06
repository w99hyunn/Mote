using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Mote.Planet
{
    public sealed class PlanetFriendCard : MonoBehaviour
    {
        [SerializeField] private Button open, primary, secondary, visit;
        [SerializeField] private TMP_Text handle, state, primaryLabel, secondaryLabel;
        [SerializeField] private Image symbol;
        [SerializeField] private Sprite friendsIcon, requestIcon;
        [SerializeField] private GameObject arrow, actions;
        [SerializeField] private LayoutElement layout;

        [SerializeField] private Button chatShortcut, visitShortcut;
        [SerializeField] private Button unblock, more;
        [SerializeField] private TMP_Text unblockLabel;
        [SerializeField] private GameObject blockedEmblem, blockedDivider;

        internal void ShowFriend(string username, Action chat, Action<Button> travel, Action inspect)
        {
            handle.text = "@" + username;
            symbol.sprite = friendsIcon;
            state.transform.parent.gameObject.SetActive(false);
            actions.SetActive(false);
            arrow.SetActive(false);
            open.enabled = true;
            open.onClick.AddListener(() => inspect());
            layout.preferredHeight = 110;
            chatShortcut.gameObject.SetActive(true);
            visitShortcut.gameObject.SetActive(true);
            chatShortcut.onClick.AddListener(() => chat());
            visitShortcut.onClick.AddListener(() => travel(visitShortcut));
            gameObject.SetActive(true);
        }

        internal Button VisitButton => visit;

        internal void ShowBlocked(string username, string actionLabel, bool divider, Action onUnblock)
        {
            handle.richText = false;
            handle.enableAutoSizing = false;
            handle.textWrappingMode = TextWrappingModes.NoWrap;
            handle.overflowMode = TextOverflowModes.Ellipsis;
            handle.text = "@" + username;
            var rect = handle.rectTransform;
            rect.offsetMin = new Vector2(104, rect.offsetMin.y);
            rect.offsetMax = new Vector2(-294, rect.offsetMax.y);
            symbol.transform.parent.gameObject.SetActive(false);
            blockedEmblem.SetActive(true);
            blockedDivider.SetActive(divider);
            state.transform.parent.gameObject.SetActive(false);
            actions.SetActive(false);
            arrow.SetActive(false);
            open.enabled = false;
            open.targetGraphic.enabled = false;
            layout.preferredHeight = 96;
            header.anchoredPosition = new Vector2(0, -48f);
            unblockLabel.text = actionLabel;
            unblock.onClick.AddListener(() => onUnblock());
            unblock.gameObject.SetActive(true);
            gameObject.SetActive(true);
        }

        internal void ShowProfileOptions(Action onOpen)
        {
            var badge = (RectTransform)state.rectTransform.parent;
            badge.anchoredPosition += new Vector2(-82f, 0f);
            var rect = handle.rectTransform;
            handle.textWrappingMode = TextWrappingModes.NoWrap;
            handle.overflowMode = TextOverflowModes.Ellipsis;
            rect.offsetMax = new Vector2(badge.gameObject.activeSelf ? -332f : -120f, rect.offsetMax.y);
            more.onClick.AddListener(() => onOpen());
            more.gameObject.SetActive(true);
        }

        internal void Show(string username, string relation, bool request, Action inspect)
        {
            handle.text = "@" + username;
            state.text = relation;
            state.transform.parent.gameObject.SetActive(!string.IsNullOrEmpty(relation));
            symbol.sprite = request ? requestIcon : friendsIcon;
            bool detail = inspect == null;
            actions.SetActive(detail);
            arrow.SetActive(!detail);
            open.enabled = !detail;
            layout.preferredHeight = detail ? 236 : 110;
            if (!detail) open.onClick.AddListener(() => inspect());
            gameObject.SetActive(true);
        }

        [SerializeField] private RectTransform header;
        [SerializeField] private TMP_Text conversationPreview;
        [SerializeField] private Sprite chatIcon;

        internal void ShowConversation(string username, string preview, Action inspect)
        {
            Show(username, "", false, inspect);
            layout.preferredHeight = 144;
            header.anchorMin = new Vector2(0, .5f);
            header.anchorMax = new Vector2(1, .5f);
            header.anchoredPosition = Vector2.zero;
            symbol.sprite = chatIcon;
            if (string.IsNullOrWhiteSpace(preview)) return;
            conversationPreview.text = preview;
            conversationPreview.gameObject.SetActive(true);
            var rect = handle.rectTransform;
            rect.anchoredPosition = new Vector2(conversationPreview.rectTransform.anchoredPosition.x, -36f);
            rect.sizeDelta = new Vector2(conversationPreview.rectTransform.sizeDelta.x, 44f);
        }

        internal void SetRelationshipActionsEnabled(bool enabled)
        {
            primary.interactable = enabled;
            secondary.interactable = enabled;
        }

        internal void SetActions(string label, Action act, string alternate, Action other, Action travel)
        {
            primary.gameObject.SetActive(act != null);
            secondary.gameObject.SetActive(other != null);
            primaryLabel.text = label;
            secondaryLabel.text = alternate;
            if (act != null) primary.onClick.AddListener(() => act());
            if (other != null) secondary.onClick.AddListener(() => other());
            visit.onClick.AddListener(() => travel());
        }
    }
}
