using System;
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
        [SerializeField] private Button retry, visitInvitation;
        [SerializeField] private Color sentColor, receivedColor;

        internal void Bind(string text, bool mine, string time, Action resend, Action openInvitation)
        {
            line.reverseArrangement = mine;
            bubble.color = mine ? sentColor : receivedColor;
            message.transform.parent.gameObject.SetActive(openInvitation == null);
            message.text = text;
            visitInvitation.gameObject.SetActive(openInvitation != null);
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
