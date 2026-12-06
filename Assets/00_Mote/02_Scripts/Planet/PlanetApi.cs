using Mote.UI;
using System;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using Unity.Services.Authentication;
using Unity.Services.Core;
using UnityEngine;
using UnityEngine.Networking;

namespace Mote.Planet
{
    [Serializable] public struct PlanetItem
    {
        public string id, kind, giftFrom;
        public int yaw;
        public float x, y, z;
        public Vector3 Direction => new Vector3(x,y,z);
    }
    [Serializable] public class PlanetNote { public long seq; public string id, author, authorHandle, text; public PlanetItem place; }
    [Serializable] public class PlanetData
    {
        public string owner;
        [NonSerialized] internal Dictionary<string, string> handles;
        public int sky, terrain, grass;
        public int revision;
        public PlanetItem[] items = Array.Empty<PlanetItem>();
        public PlanetNote[] notes = Array.Empty<PlanetNote>();
    }

    internal static class PlanetApi
    {
        internal static SocialProfile Identity { private get; set; }
        internal static SocialProfile MyProfile => Player != null && Identity?.playerId == Player ? Identity : null;
        internal static PlanetData OwnPlanet { get; private set; }
        internal static float HomeReadTime { get; private set; }
        [Serializable] internal sealed class LoginProfile : SocialProfile
        {
            public string cacheKey;
            public bool needsHandle;
            public long adFreeSeconds;
            public string[] ownedDecorations;
        }
        internal static double AdFreeUntil { get; set; }
        internal static string[] OwnedDecorations { get; set; } = Array.Empty<string>();
        private static PlanetFavorites favorites;
        internal static PlanetFavorites Favorites => cachePlayer != null && cachePlayer == Player ? favorites : null;
        private static string cachePlayer, cacheKey;

        internal static void SetLogin(LoginProfile profile)
        {
            if (profile == null || OwnPlanet?.owner != profile.playerId) OwnPlanet = null;
            Identity = profile;
            AdFreeUntil = Time.realtimeSinceStartupAsDouble + (profile?.adFreeSeconds ?? 0);
            OwnedDecorations = profile?.ownedDecorations ?? Array.Empty<string>();
            cachePlayer = profile?.playerId;
            cacheKey = profile?.cacheKey;
            favorites = profile == null ? null : new PlanetFavorites(profile.playerId);
            if (profile != null)
            {
                profile.cacheKey = null;
                _ = favorites.Preload();
            }
        }

        internal static ChatHistoryCache CreateHistoryCache(string player) =>
            player == cachePlayer && Endpoint != null && !string.IsNullOrEmpty(cacheKey)
                ? new ChatHistoryCache(player, Endpoint, cacheKey) : null;

        internal static Uri Endpoint { get; set; }
        internal static string Player => UnityServices.State == ServicesInitializationState.Initialized &&
            AuthenticationService.Instance.IsAuthorized ? AuthenticationService.Instance.PlayerId : null;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset() { Endpoint = null; SetLogin(null); OwnPlanet = null; }
        [Serializable] private class Gift { public int revision, slot; }
        [Serializable] private class Layout { public int revision, sky, terrain, grass; public PlanetItem[] items; }
        [Serializable] private class Note { public string id, text, placeId; }

        internal static async Task<string> Send(string path, string method, string body = null)
        {
            if (Player == null || Endpoint == null) throw new InvalidOperationException(MoteLocalization.Get("LoginOnTitle"));
            using var r = new UnityWebRequest(new Uri(Endpoint, "/api/planets/" + path), method);
            r.downloadHandler = new DownloadHandlerBuffer();
            r.SetRequestHeader("Authorization", "Bearer " + AuthenticationService.Instance.AccessToken);
            if (body != null)
            {
                r.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(body));
                r.SetRequestHeader("Content-Type", "application/json");
            }
            r.timeout = method == "DELETE" && path == "me/account" ? 120 : 12;
            r.redirectLimit = 0;
            try { await r.SendWebRequest(); }
            catch (Exception) when (r.result != UnityWebRequest.Result.Success) { }
            if (r.result != UnityWebRequest.Result.Success)
            {
                if(path.StartsWith("social/"))
                    throw new InvalidOperationException(r.responseCode==409?MoteLocalization.Get("HandleTaken"):
                        r.responseCode==400?MoteLocalization.Get("CheckHandle"):
                        r.responseCode==403?MoteLocalization.Get("ChatRequiresFriend"):MoteLocalization.Get("SocialServerUnavailable"));
                throw new InvalidOperationException(r.responseCode == 404 ? MoteLocalization.Get("PlanetMissing") :
                    r.responseCode == 409 ? MoteLocalization.Get("PlanetChangedElsewhere") :
                    MoteLocalization.Get("ServerUnavailable"));
            }
            return r.downloadHandler.text;
        }
        internal static async Task<SocialProfile[]> LookupProfiles(string[] playerIds)
        {
            var request = JsonUtility.ToJson(new ProfileIds { playerIds = playerIds });
            return JsonUtility.FromJson<ProfilesPage>(await Send("social/lookup", "POST", request)).items;
        }

        internal static async Task<SocialProfile[]> Search(string query) =>
            JsonUtility.FromJson<ProfilesPage>(await Send("social/search?q="+Uri.EscapeDataString(query),"GET")).items;
        internal static async Task<PlanetData> Read(string owner)
        {
            var player = Player;
            var planet = JsonUtility.FromJson<PlanetData>(await Send(Uri.EscapeDataString(owner), "GET"));
            if (planet == null || planet.owner != owner || Player != player)
                throw new InvalidOperationException(MoteLocalization.Get("PlanetLoadFailed"));
            var missing = planet.notes.Where(n => n.author != player && !string.IsNullOrEmpty(n.author) && string.IsNullOrEmpty(n.authorHandle))
                .Select(n => n.author).Concat(planet.items.Select(item => item.giftFrom)
                    .Where(id => !string.IsNullOrEmpty(id) && id != player)).Distinct().ToArray();
            if (missing.Length > 0)
            {
                try
                {
                    planet.handles = new Dictionary<string, string>();
                    for (int i = 0; i < missing.Length; i += 200)
                    {
                        foreach (var profile in await LookupProfiles(missing.Skip(i).Take(200).ToArray()))
                            planet.handles[profile.playerId] = profile.handle;
                    }
                    foreach (var note in planet.notes)
                        if (note.author != null && planet.handles.TryGetValue(note.author, out var handle)) note.authorHandle = handle;
                }
                catch (InvalidOperationException) { /* Keep the planet available if the profile lookup is offline. */ }
                if (Player != player) throw new OperationCanceledException();
            }
            if (owner == player)
            {
                OwnPlanet = planet;
                HomeReadTime = Time.realtimeSinceStartup;
            }
            return planet;
        }
        internal static Task Save(int revision, PlanetItem[] items, int sky, int terrain, int grass) =>
            Send("me/layout", "PUT", JsonUtility.ToJson(new Layout { revision=revision, items=items, sky=sky, terrain=terrain, grass=grass }));
        internal static Task LeaveGift(string owner, int revision, int slot) =>
            Send(Uri.EscapeDataString(owner)+"/gifts", "POST", JsonUtility.ToJson(new Gift { revision=revision, slot=slot }));
        internal static Task DeleteNote(long seq) => Send("me/notes/"+seq,"DELETE");
        internal static Task Write(string owner, string id, string text, string placeId) =>
            Send(Uri.EscapeDataString(owner)+"/notes","POST", JsonUtility.ToJson(new Note { id=id, text=text, placeId=placeId }));
    }
}
