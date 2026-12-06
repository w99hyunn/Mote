using System;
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

        internal void Rebase(PlanetData baseline, PlanetData latest)
        {
            var original = baseline.items.ToDictionary(item => item.id, StringComparer.Ordinal);
            var local = Items.ToDictionary(item => item.id, StringComparer.Ordinal);
            var merged = new List<PlanetItem>(latest.items.Length);
            foreach (var remote in latest.items)
            {
                if (!original.TryGetValue(remote.id, out var before))
                {
                    merged.Add(remote);
                    continue;
                }
                if (!local.TryGetValue(remote.id, out var edited)) continue;
                var result = remote;
                if (edited.yaw != before.yaw) result.yaw = edited.yaw;
                if (edited.Direction != before.Direction)
                {
                    result.x = edited.x;
                    result.y = edited.y;
                    result.z = edited.z;
                }
                merged.Add(result);
            }
            merged.AddRange(Items.Where(item => !original.ContainsKey(item.id)));
            Items.Clear();
            Items.AddRange(merged);
            if (Sky == baseline.sky) Sky = latest.sky;
            if (Terrain == baseline.terrain) Terrain = latest.terrain;
            if (Grass == baseline.grass) Grass = latest.grass;
            PreviousItems = null;
        }
    }
}
