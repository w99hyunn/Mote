using System;
using Mote.UI;
using UnityEngine;
using UnityEngine.Localization;

namespace Mote.Planet
{
    [CreateAssetMenu(menuName = "Mote/Planet Decoration Catalog")]
    public sealed class PlanetDecorationCatalog : ScriptableObject
    {
        public enum Shelf { Nature, Shelter, Gifts }

        [Serializable]
        public struct Decoration
        {
            public string kind;
            public bool requiresPurchase;
            public string displayName;
            [SerializeField] private LocalizedString localizedName;
            internal LocalizedString NameReference => localizedName;
            public string Name => localizedName != null && !localizedName.IsEmpty ? localizedName.GetLocalizedString() : displayName;
            public Sprite preview;
            public Shelf shelf;
            public GameObject model;
            public GameObject gift;
        }

        [Serializable]
        public struct SkyPreset
        {
            public string displayName;
            [SerializeField] private LocalizedString localizedName;
            internal LocalizedString NameReference => localizedName;
            public string Name => localizedName != null && !localizedName.IsEmpty ? localizedName.GetLocalizedString() : displayName;
            public Material material;
            public Material cloudMaterial;
            public Sprite preview;
        }

        [Serializable]
        public struct TerrainPreset
        {
            public string displayName;
            [SerializeField] private LocalizedString localizedName;
            internal LocalizedString NameReference => localizedName;
            public string Name => localizedName != null && !localizedName.IsEmpty ? localizedName.GetLocalizedString() : displayName;
            public Sprite preview;
            [Range(0, 2)] public int waterLayout;
        }

        [Serializable]
        public struct GrassPalette
        {
            public string displayName;
            public LocalizedString localizedName;
            public Sprite preview;
            public Vector3 pigmentScale;
            public Color deepWater, openWater, shallows;
            public bool snowCovered;
        }

        [SerializeField] private GrassPalette[] grasses;
        public int GrassCount => grasses.Length;
        public GrassPalette Grass(int index) => grasses[index >= 0 && index < grasses.Length ? index : 0];

        [SerializeField] private TerrainPreset[] terrains;
        public int TerrainCount => terrains.Length;
        public TerrainPreset Terrain(int index) => terrains[index >= 0 && index < terrains.Length ? index : 0];

        [SerializeField] private SkyPreset[] skies;
        public int SkyCount => skies.Length;
        public int DecorationCount => entries.Length;
        public SkyPreset Sky(int index) => skies[index >= 0 && index < skies.Length ? index : 0];

        [SerializeField] private Decoration[] entries;
        public Decoration this[int index] => entries[index];
        public int IndexOf(string kind) => Array.FindIndex(entries, entry => entry.kind == kind);
        public string NameOf(string kind) => Array.Find(entries, entry => entry.kind == kind).Name ?? MoteLocalization.Get("Decoration");

        public void Draw(PlanetItem item, PlanetView surface, Transform parent, bool enablePicking = false)
        {
            int index = Array.FindIndex(entries, entry => entry.kind == item.kind);
            if (index < 0)
            {
                // Preserve the saved slot for clients with an older catalog.
                var placeholder = new GameObject("Unavailable decoration").transform;
                placeholder.SetParent(parent, false);
                surface.PlaceOnSurface(placeholder, item.Direction.normalized, item.yaw);
                return;
            }
            Decoration decoration = entries[index];
            Transform model = Instantiate(decoration.model, parent, false).transform;
            Vector3 direction = item.Direction.normalized;
            surface.PlaceOnSurface(model, direction, item.yaw);
            if (decoration.gift && !string.IsNullOrEmpty(item.giftFrom))
                Instantiate(decoration.gift, model, false);
            if (enablePicking)
                foreach (var collider in model.GetComponentsInChildren<MeshCollider>())
                    collider.enabled = true;
        }
    }
}
