internal sealed class ShopProducts
{
    internal const string AdFreePass = "mote_ad_free_30d";
    internal sealed record Product(string Id, string? DecorationKind);
    private readonly Dictionary<string, Product> products = new(StringComparer.Ordinal);

    internal ShopProducts(IConfiguration configuration)
    {
        products.Add(AdFreePass, new(AdFreePass, null));

        foreach (var entry in configuration.GetSection("Shop:Decorations").GetChildren())
        {
            var kind = entry["Kind"];
            if (string.IsNullOrWhiteSpace(kind) || Planets.IsFreeDecoration(kind))
                throw new InvalidOperationException($"Shop decoration '{entry.Key}' needs a non-free Kind.");
            products.Add(entry.Key, new(entry.Key, kind));
        }
    }

    internal IEnumerable<Product> Filter(IReadOnlySet<string> activeIds) =>
        products.Values.Where(product => activeIds.Contains(product.Id));

    internal Product? Find(string id) => products.GetValueOrDefault(id);
}
