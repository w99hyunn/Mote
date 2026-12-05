using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Google.Apis.Auth.OAuth2;
using Npgsql;

internal static class AdFreeShop
{
    private const string Package = "com.OpenFrame.Mote";
    private static readonly Lazy<Task<GoogleCredential>> Credential = new(async () =>
        (await GoogleCredential.GetApplicationDefaultAsync()).CreateScoped("https://www.googleapis.com/auth/androidpublisher"));
    internal const string PublisherAppUrl = $"https://androidpublisher.googleapis.com/androidpublisher/v3/applications/{Package}";
    internal const string PurchasesUrl = PublisherAppUrl + "/purchases";
    internal sealed record Claim(string Token, string? ProductId = null);
    internal static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    internal static async Task<string> PlayBearer(CancellationToken ct) =>
        await ((ITokenAccess)await Credential.Value).GetAccessTokenForRequestAsync(cancellationToken: ct);

    internal static async Task MapShopAsync(this WebApplication app)
    {
        var db = app.Services.GetRequiredService<NpgsqlDataSource>();
        var products = app.Services.GetRequiredService<ShopProducts>();
        await using var setup = db.CreateCommand("""
            CREATE TABLE IF NOT EXISTS mote.ad_free_passes (
                receipt text PRIMARY KEY,
                player_id text NOT NULL REFERENCES mote.profiles(player_id) ON DELETE CASCADE,
                expires_at timestamptz NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ad_free_player_expiry ON mote.ad_free_passes(player_id, expires_at DESC);
            CREATE TABLE IF NOT EXISTS mote.shop_receipts (
                receipt text PRIMARY KEY,
                player_id text NOT NULL REFERENCES mote.profiles(player_id) ON DELETE CASCADE,
                product_id text NOT NULL
            );
            ALTER TABLE mote.shop_receipts ADD COLUMN IF NOT EXISTS revoked boolean NOT NULL DEFAULT false;
            CREATE INDEX IF NOT EXISTS shop_receipts_player ON mote.shop_receipts(player_id);
            CREATE TABLE IF NOT EXISTS mote.shop_decoration_grants (
                receipt text PRIMARY KEY REFERENCES mote.shop_receipts(receipt) ON DELETE CASCADE,
                player_id text NOT NULL REFERENCES mote.profiles(player_id) ON DELETE CASCADE,
                kind text NOT NULL
            );
            CREATE INDEX IF NOT EXISTS shop_decoration_grants_owner ON mote.shop_decoration_grants(player_id, kind);
            INSERT INTO mote.shop_receipts(receipt, player_id, product_id)
            SELECT receipt, player_id, 'mote_ad_free_30d' FROM mote.ad_free_passes
            ON CONFLICT DO NOTHING;
            """);
        await setup.ExecuteNonQueryAsync();
        var shop = app.MapGroup("/api/planets/shop").RequireAuthorization();
        shop.MapGet("/visibility", async (ClaimsPrincipal user, PlayShopAvailability availability, CancellationToken ct) =>
        {
            var activeIds = await availability.Read(ct);
            if (activeIds == null) return Results.StatusCode(503);
            var visible = products.Filter(activeIds).ToArray();
            return Results.Ok(new
            {
                visibleProductIds = visible.Select(product => product.Id).ToArray(),
                decorationProducts = visible.Where(product => product.DecorationKind != null)
                    .Select(product => new { productId = product.Id, kind = product.DecorationKind }).ToArray(),
                ownedDecorations = await OwnedDecorations(db, user.FindFirstValue("sub")!, ct)
            });
        });
        shop.MapGet("/history", async (ClaimsPrincipal user, CancellationToken ct) =>
        {
            string player = user.FindFirstValue("sub")!;
            await using var history = db.CreateCommand("SELECT count(*) FROM mote.shop_receipts WHERE player_id=$1");
            history.Parameters.AddWithValue(player);
            return Results.Ok(new { purchaseCount = (long)(await history.ExecuteScalarAsync(ct))!,
                remainingSeconds = await Remaining(db, player, ct), ownedDecorations = await OwnedDecorations(db, player, ct) });
        });
        shop.MapGet("/pass", async (ClaimsPrincipal user, CancellationToken ct) =>
            Results.Ok(new { remainingSeconds = await Remaining(db, user.FindFirstValue("sub")!, ct) }));
        shop.MapPost("/google", async (Claim claim, ClaimsPrincipal user, IHttpClientFactory clients, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(claim.Token) || claim.Token.Length > 4096) return Results.BadRequest();
            // Older clients omit the product ID and only sell the 30-day pass.
            string productId = claim.ProductId ?? ShopProducts.AdFreePass;
            var player = user.FindFirstValue("sub")!;
            var receipt = Hash(claim.Token);
            await using var known = db.CreateCommand("SELECT player_id, revoked FROM mote.shop_receipts WHERE receipt=$1 AND product_id=$2");
            known.Parameters.AddWithValue(receipt);
            known.Parameters.AddWithValue(productId);
            await using (var rows = await known.ExecuteReaderAsync(ct))
            {
                if (await rows.ReadAsync(ct))
                {
                    if (rows.GetString(0) != player) return Results.Forbid();
                    if (rows.GetBoolean(1)) return Results.StatusCode(410);
                    await rows.DisposeAsync();
                    return Results.Ok(await Access(db, player, ct));
                }
            }

            // New receipts need a supported server-side grant before the store may confirm them.
            var product = products.Find(productId);
            if (product == null) return Results.BadRequest();
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"{PurchasesUrl}/products/{Uri.EscapeDataString(productId)}/tokens/{Uri.EscapeDataString(claim.Token)}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await PlayBearer(ct));
            // Purchase tokens are URL segments. Suppress the default HttpClient URL logger.
            using var response = await clients.CreateClient("PlayBilling").SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                string reason = "unknown";
                try
                {
                    using var failure = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(ct));
                    if (failure.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object &&
                        error.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array &&
                        errors.GetArrayLength() > 0 && errors[0].TryGetProperty("reason", out var code) &&
                        code.ValueKind == JsonValueKind.String && code.GetString() is { Length: > 0 and <= 64 } value &&
                        value.All(char.IsAsciiLetterOrDigit))
                        reason = value;
                }
                catch (JsonException) { }
                app.Logger.LogWarning("Play purchase verification returned HTTP {Status} ({Reason})", (int)response.StatusCode, reason);
                return response.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.BadRequest
                    ? Results.BadRequest() : Results.StatusCode(503);
            }
            using var json = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(ct));
            var purchase = json.RootElement;
            if (!purchase.TryGetProperty("purchaseState", out var state) || state.GetInt32() != 0 ||
                !purchase.TryGetProperty("consumptionState", out var consumption) || consumption.GetInt32() != 0 ||
                !purchase.TryGetProperty("obfuscatedExternalAccountId", out var account) || account.GetString() != Hash(player))
                return Results.BadRequest();
            var quantity = purchase.TryGetProperty("quantity", out var count) ? count.GetInt32() : 1;
            if (quantity < 1 || (product.DecorationKind != null && quantity != 1)) return Results.BadRequest();
            await using var connection = await db.OpenConnectionAsync(ct);
            await using var transaction = await connection.BeginTransactionAsync(ct);
            await using var gate = new NpgsqlCommand("SELECT player_id FROM mote.profiles WHERE player_id=$1 FOR UPDATE", connection, transaction);
            gate.Parameters.AddWithValue(player);
            if (await gate.ExecuteScalarAsync(ct) == null) return Results.Forbid();
            await using var record = new NpgsqlCommand("""
                INSERT INTO mote.shop_receipts(receipt, player_id, product_id) VALUES ($1,$2,$3)
                ON CONFLICT DO NOTHING
                """, connection, transaction);
            record.Parameters.AddWithValue(receipt);
            record.Parameters.AddWithValue(player);
            record.Parameters.AddWithValue(productId);
            if (await record.ExecuteNonQueryAsync(ct) == 0)
            {
                // Concurrent confirmations can only reuse a receipt for its original owner and SKU.
                await using var existing = new NpgsqlCommand("""
                    SELECT revoked FROM mote.shop_receipts WHERE receipt=$1 AND player_id=$2 AND product_id=$3
                    """, connection, transaction);
                existing.Parameters.AddWithValue(receipt);
                existing.Parameters.AddWithValue(player);
                existing.Parameters.AddWithValue(productId);
                if (await existing.ExecuteScalarAsync(ct) is not bool revoked) return Results.Forbid();
                if (revoked) return Results.StatusCode(410);
            }
            else if (product.DecorationKind is string kind)
            {
                await using var grant = new NpgsqlCommand("""
                    INSERT INTO mote.shop_decoration_grants(receipt, player_id, kind) VALUES ($1,$2,$3)
                    """, connection, transaction);
                grant.Parameters.AddWithValue(receipt);
                grant.Parameters.AddWithValue(player);
                grant.Parameters.AddWithValue(kind);
                await grant.ExecuteNonQueryAsync(ct);
            }
            else
            {
                await using var grant = new NpgsqlCommand("""
                INSERT INTO mote.ad_free_passes(receipt, player_id, expires_at)
                SELECT $1, $2, greatest(CURRENT_TIMESTAMP, max(expires_at)) + interval '720 hours' * $3
                FROM mote.ad_free_passes WHERE player_id=$2
                ON CONFLICT(receipt) DO NOTHING
                """, connection, transaction);
                grant.Parameters.AddWithValue(receipt);
                grant.Parameters.AddWithValue(player);
                grant.Parameters.AddWithValue(quantity);
                await grant.ExecuteNonQueryAsync(ct);
            }
            await transaction.CommitAsync(ct);
            return Results.Ok(await Access(db, player, ct));
        });
    }

    private static async Task<object> Access(NpgsqlDataSource db, string player, CancellationToken ct) => new
    {
        remainingSeconds = await Remaining(db, player, ct),
        ownedDecorations = await OwnedDecorations(db, player, ct)
    };

    internal static async Task<string[]> OwnedDecorations(NpgsqlDataSource db, string player, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("SELECT DISTINCT kind FROM mote.shop_decoration_grants WHERE player_id=$1");
        cmd.Parameters.AddWithValue(player);
        await using var rows = await cmd.ExecuteReaderAsync(ct);
        var kinds = new List<string>();
        while (await rows.ReadAsync(ct)) kinds.Add(rows.GetString(0));
        return kinds.ToArray();
    }

    internal static async Task<long> Remaining(NpgsqlDataSource db, string player, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("""
            SELECT greatest(0, ceil(extract(epoch FROM max(expires_at)-CURRENT_TIMESTAMP)))::bigint
            FROM mote.ad_free_passes WHERE player_id=$1
            """);
        cmd.Parameters.AddWithValue(player);
        return (long)(await cmd.ExecuteScalarAsync(ct))!;
    }
}
