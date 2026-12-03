using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Mote.Planet
{
    public sealed class GuestbookEntry : MonoBehaviour
    {
        [SerializeField] private TMP_Text author, body, visitLabel;
        [SerializeField] private Button visit, delete, retry;
        [SerializeField] private Button placeButton;
        private PlanetNote boundNote;
        private Action<PlanetNote> focusPlace;
        private Action resend;
        private long sequence;
        private Action<long> requestDelete;
        private string writer;
        private string authorHandle;
        private Action<string, string> openPlanet;

        private void Awake()
        {
            placeButton.onClick.AddListener(() => focusPlace(boundNote));
            retry.onClick.AddListener(() => resend?.Invoke());
            visit.onClick.AddListener(() => openPlanet(writer, authorHandle));
            delete.onClick.AddListener(() => requestDelete(sequence));
        }

        internal void Bind(PlanetNote note, string owner, string handle, Action<string, string> open, Action<long> remove, Action retrySend,
            Action<PlanetNote> focus, string placeName)
        {
            boundNote = note;
            focusPlace = focus;
            resend=retrySend;
            retry.gameObject.SetActive(resend!=null);
            sequence = note.seq;
            requestDelete = remove;
            delete.gameObject.SetActive(sequence > 0 && owner != null && owner == PlanetApi.Player);
            writer = note.author;
            openPlanet = open;
            bool mine = writer == PlanetApi.Player;
            authorHandle = handle;
            author.text = placeName != null ? placeName + "에서 남긴 인사"
                : mine ? "내가 남긴 인사" : writer == owner ? "행성 주인의 인사" : "방문자의 인사";
            bool canVisit = !string.IsNullOrEmpty(handle) && !mine && writer != owner;
            visitLabel.text = canVisit ? "@" + handle : string.Empty;
            visit.gameObject.SetActive(canVisit);
            body.text = note.text;
        }
    }
}
