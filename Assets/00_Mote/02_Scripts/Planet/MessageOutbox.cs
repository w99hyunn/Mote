using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Mote.Planet
{
    internal sealed class LocalPost
    {
        internal readonly string id = Guid.NewGuid().ToString();
        internal readonly string sender, target, text;
        internal readonly PlanetItem place;
        internal readonly float[] viewpoint;
        internal readonly long sentAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        internal bool failed, accepted;

        internal LocalPost(string sender, string target, string text, PlanetItem place = default, float[] viewpoint = null,
            string messageId = null, long? timestamp = null)
        {
            if (messageId != null) id = messageId;
            if (timestamp.HasValue) sentAt = timestamp.Value;
            this.sender = sender;
            this.target = target;
            this.text = text;
            this.place = place;
            this.viewpoint = viewpoint;
        }
    }

    internal sealed class MessageOutbox
    {
        private readonly List<LocalPost> posts = new();
        private Task tail = Task.CompletedTask;
        private ChatHistoryCache storage;
        private Task saved = Task.CompletedTask;
        internal async Task Restore(ChatHistoryCache cache, string player, HashSet<string> allowed)
        {
            if (cache == null) return;
            if (storage == null)
            {
                storage = cache;
                ChatEntry[] entries;
                try { entries = await cache.ReadOutbox(); }
                catch (Exception error)
                {
                    UnityEngine.Debug.LogWarning("Outbox cache unavailable: " + error.GetType().Name);
                    return;
                }
                if (PlanetApi.Player != player || PlanetApi.Messenger?.ChatOutbox != this) return;
                foreach (var item in entries ?? Array.Empty<ChatEntry>())
                    if (item != null && allowed.Contains(item.target) && Guid.TryParse(item.id, out _) &&
                        item.sender == player && !posts.Any(p => p.id == item.id))
                        posts.Add(new LocalPost(player, item.target, item.text, viewpoint: item.viewpoint,
                            messageId: item.id, timestamp: item.sentAt) { failed = true });
            }
            posts.RemoveAll(p => !allowed.Contains(p.target));
            Save();
        }

        private void Save()
        {
            if (storage == null || PlanetApi.Messenger?.ChatOutbox != this) return;
            saved = storage.StoreOutbox(posts.Where(p => !p.accepted).Select(p => new ChatEntry
            {
                id = p.id, sender = p.sender, target = p.target, text = p.text, sentAt = p.sentAt, viewpoint = p.viewpoint
            }).ToArray());
        }
        internal IEnumerable<LocalPost> For(string sender, string target) =>
            posts.Where(p => p.sender == sender && p.target == target);

        internal LocalPost Add(string sender, string target, string text, PlanetItem place = default, float[] viewpoint = null)
        {
            var post = new LocalPost(sender,target,text,place,viewpoint);
            posts.Add(post);
            Save();
            return post;
        }

        internal Task Send(LocalPost post, Func<LocalPost,Task> write)
        {
            post.failed = false;
            return tail = SendAfter(tail,post,write);
        }

        private async Task SendAfter(Task previous, LocalPost post, Func<LocalPost,Task> write)
        {
            await previous;
            try
            {
                await saved;
                await write(post);
                post.accepted = true;
                Save();
            }
            catch(Exception) { post.failed = true; }
        }

        // Only a read started after a successful write can supersede that write
        // when an older server returns history without client message IDs.
        internal LocalPost[] Accepted(string sender,string target) =>
            For(sender,target).Where(p => p.accepted).ToArray();

        internal void Reconcile(string sender,string target,IEnumerable<string> ownIds,LocalPost[] acceptedAtRead)
        {
            var ids = new HashSet<string>(ownIds,StringComparer.OrdinalIgnoreCase);
            if (posts.RemoveAll(p => p.sender == sender && p.target == target &&
                (ids.Contains(p.id) || Array.IndexOf(acceptedAtRead,p) >= 0)) > 0) Save();
        }
    }
}
