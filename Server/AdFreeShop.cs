using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Google.Apis.Auth.OAuth2;
using Npgsql;

internal static class AdFreeShop
{
    private const string Product = "mote_ad_free_30d";
    private const string Package = "com.OpenFrame.Mote";
    private static readonly Lazy<Task<GoogleCredential>> Credential = new(async () =>
        (await GoogleCredential.GetApplicationDefaultAsync()).CreateScoped("https://www.googleapis.com/auth/androidpublisher"));
    internal sealed record Claim(string Token, string? ProductId = null);
    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    internal static async Task MapShopAsync(this WebApplication app)
    {
        var db = app.Services.GetRequiredService<NpgsqlDataSource>();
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
            CREATE INDEX IF NOT EXISTS shop_receipts_player ON mote.shop_receipts(player_id);
            INSERT INTO mote.shop_receipts(receipt, player_id, product_id)
            SELECT receipt, player_id, 'mote_ad_free_30d' FROM mote.ad_free_passes
            ON CONFLICT DO NOTHING;
            """);
        await setup.ExecuteNonQueryAsync();
        var shop = app.MapGroup("/api/planets/shop").RequireAuthorization();
        shop.MapGet("/history", async (ClaimsPrincipal user, CancellationToken ct) =>
        {
            string player = user.FindFirstValue("sub")!;
            await using var history = db.CreateCommand("SELECT count(*) FROM mote.shop_receipts WHERE player_id=$1");
            history.Parameters.AddWithValue(player);
            return Results.Ok(new { purchaseCount = (long)(await history.ExecuteScalarAsync(ct))!,
                remainingSeconds = await Remaining(db, player, ct) });
        });
        shop.MapGet("/pass", async (ClaimsPrincipal user, CancellationToken ct) =>
            Results.Ok(new { remainingSeconds = await Remaining(db, user.FindFirstValue("sub")!, ct) }));
        shop.MapPost("/google", async (Claim claim, ClaimsPrincipal user, IHttpClientFactory clients, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(claim.Token) || claim.Token.Length > 4096) return Results.BadRequest();
            // Older clients omit the product ID and only sell the 30-day pass.
            string productId = claim.ProductId ?? Product;
            var player = user.FindFirstValue("sub")!;
            var receipt = Hash(claim.Token);
            await using var known = db.CreateCommand("SELECT player_id FROM mote.shop_receipts WHERE receipt=$1 AND product_id=$2");
            known.Parameters.AddWithValue(receipt);
            known.Parameters.AddWithValue(productId);
            if (await known.ExecuteScalarAsync(ct) is string owner)
                return owner == player ? Results.Ok(new { remainingSeconds = await Remaining(db, player, ct) }) : Results.Forbid();

            // New receipts need a supported server-side grant before the store may confirm them.
            if (productId != Product) return Results.BadRequest();
            var credential = await Credential.Value;
            var bearer = await ((ITokenAccess)credential).GetAccessTokenForRequestAsync(cancellationToken: ct);
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"https://androidpublisher.googleapis.com/androidpublisher/v3/applications/{Package}/purchases/products/{Uri.EscapeDataString(productId)}/tokens/{Uri.EscapeDataString(claim.Token)}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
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
            if (quantity < 1) return Results.BadRequest();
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
                    SELECT 1 FROM mote.shop_receipts WHERE receipt=$1 AND player_id=$2 AND product_id=$3
                    """, connection, transaction);
                existing.Parameters.AddWithValue(receipt);
                existing.Parameters.AddWithValue(player);
                existing.Parameters.AddWithValue(productId);
                if (await existing.ExecuteScalarAsync(ct) == null) return Results.Forbid();
            }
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
            await transaction.CommitAsync(ct);
            return Results.Ok(new { remainingSeconds = await Remaining(db, player, ct) });
        });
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
