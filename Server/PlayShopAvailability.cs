using System.Net.Http.Headers;
using System.Text.Json;

internal sealed class PlayShopAvailability(IHttpClientFactory clients, ILogger<PlayShopAvailability> logger)
{
    private readonly SemaphoreSlim refresh = new(1, 1);
    private IReadOnlySet<string>? activeIds;
    private DateTimeOffset validUntil;

    internal async Task<IReadOnlySet<string>?> Read(CancellationToken ct)
    {
        await refresh.WaitAsync(ct);
        try
        {
            if (DateTimeOffset.UtcNow < validUntil) return activeIds;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            try
            {
                activeIds = await Fetch(timeout.Token);
                validUntil = DateTimeOffset.UtcNow.AddSeconds(15);
            }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                activeIds = null;
                validUntil = DateTimeOffset.UtcNow.AddSeconds(5);
                logger.LogWarning("Play catalog query failed ({ErrorType}, {Status})", error.GetType().Name,
                    (error as HttpRequestException)?.StatusCode);
            }
            return activeIds;
        }
        finally { refresh.Release(); }
    }

    private async Task<HashSet<string>> Fetch(CancellationToken ct)
    {
        using var client = clients.CreateClient("PlayBilling");
        var bearer = await AdFreeShop.PlayBearer(ct);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        string? pageToken = null;
        do
        {
            var url = AdFreeShop.PublisherAppUrl + "/oneTimeProducts";
            if (pageToken != null) url += "?pageToken=" + Uri.EscapeDataString(pageToken);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            using var response = await client.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            using var page = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(ct));
            ReadActiveIds(page.RootElement, ids);
            pageToken = page.RootElement.TryGetProperty("nextPageToken", out var next) ? next.GetString() : null;
        } while (!string.IsNullOrEmpty(pageToken));
        return ids;
    }

    internal static void ReadActiveIds(JsonElement page, HashSet<string> ids)
    {
        if (!page.TryGetProperty("oneTimeProducts", out var products)) return;
        foreach (var product in products.EnumerateArray())
        {
            if (product.TryGetProperty("productId", out var id) && id.GetString() is { Length: > 0 } value &&
                product.TryGetProperty("purchaseOptions", out var options) &&
                options.EnumerateArray().Any(option => option.TryGetProperty("buyOption", out _) &&
                    option.TryGetProperty("state", out var state) && state.GetString() == "ACTIVE"))
                ids.Add(value);
        }
    }
}
