using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Unity.Services.Friends;
using Unity.Services.Friends.Notifications;
using UnityEngine;

namespace Mote.Planet
{
    internal sealed class PlanetSocialModel
    {
        internal PlanetData OwnPlanet;
        internal SocialProfile[] SearchResults;
        internal Dictionary<string, SocialProfile> Profiles = new();
        internal Dictionary<string, Conversation> Conversations = new();
        internal readonly Dictionary<string, ChatEntry[]> Messages = new();
        internal readonly HashSet<string> NotifiedRequests = new();
        internal readonly MessageOutbox ChatOutbox = new();
        internal ChatHistoryCache History;
        internal Task<string[]> InitialBlocks;
        internal Task<Dictionary<string, ChatEntry[]>> CachedRooms;
        internal HashSet<string> CachedPeers;
        internal float Started;
        private IFriendsService connection;
        internal event System.Action<IMessageReceivedEvent> Received;
        internal Task<InboxPage> InitialInbox;
        internal Task<SocialProfile[]> ProfileRefresh;

        internal static ChatEntry[] MergePage(ChatEntry[] cached, ChatEntry[] items)
        {
            if (cached.Length == 0 || items.Length >= 50 || (items.Length > 0 && items[0].seq <= cached.Last().seq)) return items;
            if (items.Length == 0) return cached;
            return cached.Skip(System.Math.Max(0, cached.Length + items.Length - 50)).Concat(items).ToArray();
        }

        private void OnMessage(IMessageReceivedEvent notice)
        {
            InitialInbox = null;
            Received?.Invoke(notice);
        }

        internal void Disconnect()
        {
            if (connection != null) connection.MessageReceived -= OnMessage;
            connection = null;
            Received = null;
        }

        internal void Subscribe(IFriendsService friends)
        {
            if (connection != null) return;
            connection = friends;
            friends.MessageReceived += OnMessage;
        }

        private static async Task<InboxPage> Preview()
        {
            try { return JsonUtility.FromJson<InboxPage>(await PlanetApi.Send("social/inbox", "GET")); }
            catch (System.Exception) { return null; }
        }

        internal void Begin(string player)
        {
            Started = Time.realtimeSinceStartup;
            InitialBlocks = Connect(player);
        }

        private async Task<string[]> Connect(string player)
        {
            try
            {
                var friends = FriendsService.Instance;
                var connect = friends.InitializeAsync();
                var blocks = PlanetApi.ReadBlocks();
                await Task.WhenAll(connect, blocks);
                if (PlanetApi.Messenger != this || PlanetApi.Player != player) return null;
                var blocked = await blocks;
                Subscribe(friends);
                CachedPeers = friends.Friends.Select(x => x.Member.Id)
                    .Except(friends.Blocks.Select(x => x.Member.Id)).Except(blocked).ToHashSet();
                History ??= PlanetApi.CreateHistoryCache(player);
                if (CachedPeers.Count > 0) InitialInbox = Preview();
                CachedRooms = History?.ReadFriends(CachedPeers.ToArray());
                var ids = friends.Friends.Concat(friends.IncomingFriendRequests).Concat(friends.OutgoingFriendRequests)
                    .Select(x => x.Member.Id).Concat(blocked).Distinct().ToArray();
                ProfileRefresh = FetchProfiles(ids);
                if (History != null && ids.Length > 0)
                {
                    try
                    {
                        var saved = await History.ReadProfiles();
                        var allowed = ids.ToHashSet();
                        foreach (var profile in saved)
                            if (allowed.Contains(profile.playerId)) Profiles[profile.playerId] = profile;
                    }
                    catch (System.Exception) { /* FetchProfiles supplies the authoritative copy. */ }
                }
                if (Profiles.Count != ids.Length)
                {
                    var fresh = await ProfileRefresh;
                    if (fresh == null) return null;
                    Profiles = fresh.ToDictionary(p => p.playerId);
                    ProfileRefresh = null;
                }
                return blocked;
            }
            catch (System.Exception error)
            {
                Debug.LogWarning("Messenger startup deferred: " + error.GetType().Name);
                return null;
            }
        }

        private async Task<SocialProfile[]> FetchProfiles(string[] ids)
        {
            try
            {
                var result = new List<SocialProfile>();
                for (int i = 0; i < ids.Length; i += 200)
                {
                    if (PlanetApi.Messenger != this) return null;
                    result.AddRange(await PlanetApi.LookupProfiles(ids.Skip(i).Take(200).ToArray()));
                }
                return result.ToArray();
            }
            catch (System.Exception) { return null; }
        }
    }
}
