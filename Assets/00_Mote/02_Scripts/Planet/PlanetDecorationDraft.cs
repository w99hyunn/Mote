using System.Collections.Generic;
using System.Linq;

namespace Mote.Planet
{
    internal sealed class PlanetDecorationDraft
    {
        internal readonly List<PlanetItem> Items = new();
        internal PlanetItem[] PreviousItems;
        internal int Terrain, PreviousTerrain;
        internal int Grass, PreviousGrass;
        internal int Sky, PreviousSky;
        internal int UndoItem = -1;

        internal bool IsChanged(PlanetData saved) =>
            Grass != saved.grass || Terrain != saved.terrain || Sky != saved.sky || !Items.SequenceEqual(saved.items);

        internal void Remember(int item)
        {
            UndoItem = item;
            PreviousTerrain = Terrain;
            PreviousGrass = Grass;
            PreviousSky = Sky;
            PreviousItems = Items.ToArray();
        }
    }
}
