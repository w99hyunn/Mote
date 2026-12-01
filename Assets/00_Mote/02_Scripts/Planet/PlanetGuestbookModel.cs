using System.Linq;

namespace DoHwa.Planet
{
    internal sealed class PlanetGuestbookModel
    {
        internal readonly MessageOutbox Outbox = new();
        internal int ReadVersion;
        internal long Deleting;

        internal (PlanetNote[] notes, LocalPost[] pending) ReadVisibleNotes(PlanetData planet)
        {
            string player = PlanetApi.Player;
            string owner = planet.owner ?? player;
            var pending = Outbox.For(player, owner).Reverse().ToArray();
            var notes = pending.Select(p => new PlanetNote { id = p.id, author = p.sender, text = p.text })
                .Concat(planet.notes.Where(n => n.seq != Deleting &&
                    !pending.Any(p => n.author == p.sender && n.id == p.id))).ToArray();
            return (notes, pending);
        }
    }
}
