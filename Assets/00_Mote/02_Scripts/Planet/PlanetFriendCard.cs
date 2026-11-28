using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace DoHwa.Planet
{
    public sealed class PlanetFriendCard : MonoBehaviour
    {
        [SerializeField] private Button open, primary, secondary, visit;
        [SerializeField] private TMP_Text handle, state, primaryLabel, secondaryLabel;
        [SerializeField] private Image symbol;
        [SerializeField] private Sprite friendsIcon, requestIcon;
        [SerializeField] private GameObject arrow, actions;
        [SerializeField] private LayoutElement layout;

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
