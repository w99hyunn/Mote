using System;
using System.Collections.Generic;
using Mote.UI;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Mote.Planet
{
    public sealed class PlanetVisitView : MonoBehaviour
    {
        [SerializeField] private TMP_InputField destination;
        [SerializeField] private TMP_Text address;
        [SerializeField] private MobileButton travel, copy;
        [SerializeField] private Button home;
        [SerializeField] private Image copyFeedback;
        [SerializeField] private Sprite copySymbol, copiedSymbol;
        [SerializeField] private ScrollRect favoriteScroll;
        [SerializeField] private Button favoriteTemplate;
        private readonly List<Button> favoriteRows = new();

        internal string Destination => destination.text;
        internal Button TravelButton => travel;
        internal Button HomeButton => home;
        internal void Initialize(UnityEngine.Events.UnityAction<string> changed)
        {
            destination.onSelect.AddListener(_ => destination.readOnly = false);
            destination.onDeselect.AddListener(_ => { destination.readOnly = true; destination.ForceLabelUpdate(); });
            destination.onValueChanged.AddListener(changed);
        }
        internal void ResetEntry()
        {
            var events = EventSystem.current;
            if (events && events.currentSelectedGameObject == destination.gameObject) events.SetSelectedGameObject(null);
            destination.readOnly = true;
            destination.SetTextWithoutNotify(string.Empty);
            destination.ForceLabelUpdate();
            copyFeedback.sprite = copySymbol;
        }
        internal void ShowAddress(string text) => address.text = text;
        internal void ShowCopied() => copyFeedback.sprite = copiedSymbol;
        internal void ClearDestination() => destination.text = string.Empty;
        internal void ShowFavorites(IReadOnlyList<PlanetFavorite> favorites, string current, Action<string, Button> visit, bool resetScroll = true)
        {
            float scroll = resetScroll || !favoriteScroll.gameObject.activeInHierarchy ? 1f : favoriteScroll.verticalNormalizedPosition;
            favoriteScroll.gameObject.SetActive(favorites.Count > 0);
            for (int i = 0; i < favorites.Count; i++)
            {
                if (i == favoriteRows.Count) favoriteRows.Add(Instantiate(favoriteTemplate, favoriteScroll.content, false));
                var row = favoriteRows[i];
                var planet = favorites[i];
                row.GetComponentInChildren<TMP_Text>(true).text = "@" + planet.handle;
                row.interactable = planet.playerId != current;
                row.onClick.RemoveAllListeners();
                row.onClick.AddListener(() => visit(planet.playerId, row));
                row.gameObject.SetActive(true);
            }
            for (int i = favorites.Count; i < favoriteRows.Count; i++) favoriteRows[i].gameObject.SetActive(false);
            Canvas.ForceUpdateCanvases();
            favoriteScroll.verticalNormalizedPosition = scroll;
        }

        internal void Refresh(bool busy, bool visiting, bool hasHandle)
        {
            travel.SetAvailable(!busy && destination.text.Trim().TrimStart('@').Length > 0);
            copy.SetAvailable(hasHandle);
            home.gameObject.SetActive(visiting);
        }
    }
}
