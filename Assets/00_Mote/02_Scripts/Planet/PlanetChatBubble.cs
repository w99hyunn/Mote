using System;
using Mote.UI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Mote.Planet
{
    public sealed class PlanetChatBubble : MonoBehaviour
    {
        [SerializeField] private HorizontalLayoutGroup line;
        [SerializeField] private Image bubble;
        [SerializeField] private TMP_Text message, clock;
        [SerializeField] private Button retry;
        [SerializeField] private HoldableButton messageHold, visitInvitation;
        [SerializeField] private Color sentColor, receivedColor;

        internal void Bind(string text, bool mine, string time, Action resend, Action openInvitation, Action report)
        {
            line.reverseArrangement = mine;
            bubble.color = mine ? sentColor : receivedColor;
            message.transform.parent.gameObject.SetActive(openInvitation == null);
            message.text = text;
            visitInvitation.gameObject.SetActive(openInvitation != null);
            bubble.raycastTarget = report != null && openInvitation == null;
            messageHold.enabled = bubble.raycastTarget;
            if (report != null)
                (openInvitation == null ? messageHold : visitInvitation).Held += report;
            if (openInvitation != null) visitInvitation.onClick.AddListener(() => openInvitation());
            clock.text = time;
            clock.transform.parent.gameObject.SetActive(time.Length > 0 || resend != null);
            clock.gameObject.SetActive(time.Length > 0);
            retry.gameObject.SetActive(resend != null);
            if (resend != null) retry.onClick.AddListener(() => resend());
            gameObject.SetActive(true);
        }
    }
}
