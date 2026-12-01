using System.Collections.Generic;
using System.Linq;

namespace DoHwa.Planet
{
    internal sealed class PlanetDecorationDraft
    {
        internal readonly List<PlanetItem> Items = new();
        internal PlanetItem[] PreviousItems;
        internal int Terrain, PreviousTerrain;
        internal int Sky, PreviousSky;
        internal int UndoItem = -1;

        internal bool IsChanged(PlanetData saved) =>
            Terrain != saved.terrain || Sky != saved.sky || !Items.SequenceEqual(saved.items);

        internal void Remember(int item)
        {
            UndoItem = item;
            PreviousTerrain = Terrain;
            PreviousSky = Sky;
            PreviousItems = Items.ToArray();
        }
    }
}
