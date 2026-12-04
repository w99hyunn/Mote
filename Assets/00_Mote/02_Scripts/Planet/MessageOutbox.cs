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

        internal LocalPost(string sender, string target, string text, PlanetItem place = default, float[] viewpoint = null)
        {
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
        internal IEnumerable<LocalPost> For(string sender, string target) =>
            posts.Where(p => p.sender == sender && p.target == target);

        internal LocalPost Add(string sender, string target, string text, PlanetItem place = default, float[] viewpoint = null)
        {
            var post = new LocalPost(sender,target,text,place,viewpoint);
            posts.Add(post);
            return post;
        }

        internal Task Send(LocalPost post, Func<LocalPost,Task> write)
        {
            post.failed = false;
            return tail = SendAfter(tail,post,write);
        }

        private static async Task SendAfter(Task previous, LocalPost post, Func<LocalPost,Task> write)
        {
            await previous;
            try
            {
                await write(post);
                post.accepted = true;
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
            posts.RemoveAll(p => p.sender == sender && p.target == target &&
                (ids.Contains(p.id) || Array.IndexOf(acceptedAtRead,p) >= 0));
        }
    }
}
