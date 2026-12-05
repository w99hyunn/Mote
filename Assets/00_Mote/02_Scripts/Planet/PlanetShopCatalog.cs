using System;
using UnityEngine;
using UnityEngine.Localization;

namespace Mote.Planet
{
    [CreateAssetMenu(menuName = "Mote/Shop/Catalog")]
    public sealed class PlanetShopCatalog : ScriptableObject
    {
        [Serializable]
        public sealed class Item
        {
            public string productId, category, title, description, displayPrice;
            [SerializeField] private LocalizedString localizedCategory, localizedTitle, localizedDescription;
            public string Category => localizedCategory is { IsEmpty: false } ? localizedCategory.GetLocalizedString() : category;
            public string Title => localizedTitle is { IsEmpty: false } ? localizedTitle.GetLocalizedString() : title;
            public string Description => localizedDescription is { IsEmpty: false } ? localizedDescription.GetLocalizedString() : description;
            public UnityEngine.Purchasing.ProductType productType = UnityEngine.Purchasing.ProductType.Consumable;
            public Sprite illustration;
        }

        public Item[] items = Array.Empty<Item>();
    }
}
