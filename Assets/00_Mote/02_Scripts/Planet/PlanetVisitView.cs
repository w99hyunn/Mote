using DoHwa.UI;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace DoHwa.Planet
{
    public sealed class PlanetVisitView : MonoBehaviour
    {
        [SerializeField] private TMP_InputField destination;
        [SerializeField] private TMP_Text address;
        [SerializeField] private MobileButton travel, copy;
        [SerializeField] private Button home;
        [SerializeField] private Image copyFeedback;
        [SerializeField] private Sprite copySymbol, copiedSymbol;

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
        internal void Refresh(bool busy, bool visiting, bool hasHandle)
        {
            travel.SetAvailable(!busy && destination.text.Trim().TrimStart('@').Length > 0);
            copy.SetAvailable(hasHandle);
            home.gameObject.SetActive(visiting);
        }
    }
}
