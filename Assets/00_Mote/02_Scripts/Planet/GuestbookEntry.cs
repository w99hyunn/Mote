using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace DoHwa.Planet
{
    public sealed class GuestbookEntry : MonoBehaviour
    {
        [SerializeField] private TMP_Text author, body;
        [SerializeField] private Button visit, delete, retry;
        private Action resend;
        private long sequence;
        private Action<long> requestDelete;
        private string writer;
        private Action<string> openPlanet;

        private void Awake()
        {
            retry.onClick.AddListener(() => resend?.Invoke());
            visit.onClick.AddListener(() => openPlanet(writer));
            delete.onClick.AddListener(() => requestDelete(sequence));
        }

        internal void Bind(PlanetNote note, string owner, Action<string> open, Action<long> remove, Action retrySend)
        {
            resend=retrySend;
            retry.gameObject.SetActive(resend!=null);
            sequence = note.seq;
            requestDelete = remove;
            delete.gameObject.SetActive(sequence > 0 && owner != null && owner == PlanetApi.Player);
            writer = note.author;
            openPlanet = open;
            bool mine = writer == PlanetApi.Player;
            author.text = mine ? "내가 남긴 인사" : writer == owner ? "행성 주인의 인사" : "방문자의 인사";
            body.text = note.text;
            visit.gameObject.SetActive(!mine && writer != owner);
        }
    }
}
