using System;
using UnityEngine;

namespace Mote.Planet
{
    [CreateAssetMenu(menuName = "Mote/Shop/Catalog")]
    public sealed class PlanetShopCatalog : ScriptableObject
    {
        [Serializable]
        public sealed class Item
        {
            public string productId, category, title, description, displayPrice;
            public UnityEngine.Purchasing.ProductType productType = UnityEngine.Purchasing.ProductType.Consumable;
            public Sprite illustration;
        }

        public Item[] items = Array.Empty<Item>();
    }
}
