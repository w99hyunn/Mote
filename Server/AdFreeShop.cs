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
    private const string PlayScope = "https://www.googleapis.com/auth/androidpublisher";
    private static readonly SemaphoreSlim CredentialLock = new(1, 1);
    private static (string Path, DateTime Modified, GoogleCredential Value)? savedCredential;
    internal const string PublisherAppUrl = $"https://androidpublisher.googleapis.com/androidpublisher/v3/applications/{Package}";
    internal const string PurchasesUrl = PublisherAppUrl + "/purchases";
    internal sealed record Claim(string Token, string? ProductId = null);
    internal static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    internal static async Task<string> PlayBearer(CancellationToken ct)
    {
        try
        {
            var credential = await PlayCredential(ct);
            return await ((ITokenAccess)credential).GetAccessTokenForRequestAsync(cancellationToken: ct);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException
            or CryptographicException or Google.Apis.Auth.OAuth2.Responses.TokenResponseException or Newtonsoft.Json.JsonException)
        {
            throw new HttpRequestException("Play credentials are temporarily unavailable.");
        }
    }

    private static async Task<GoogleCredential> PlayCredential(CancellationToken ct)
    {
        GoogleCredential credential;
        string? path = Environment.GetEnvironmentVariable("GOOGLE_APPLICATION_CREDENTIALS");
        if (string.IsNullOrWhiteSpace(path))
            credential = (await GoogleCredential.GetApplicationDefaultAsync(ct)).CreateScoped(PlayScope);
        else
        {
            await CredentialLock.WaitAsync(ct);
            try
            {
                DateTime modified = File.GetLastWriteTimeUtc(path);
                if (savedCredential is not { } saved || saved.Path != path || saved.Modified != modified)
                {
                    var serviceAccount = await CredentialFactory.FromFileAsync<ServiceAccountCredential>(path, ct);
                    saved = (path, modified, GoogleCredential.FromServiceAccountCredential(serviceAccount).CreateScoped(PlayScope));
                    savedCredential = saved;
                }
                credential = saved.Value;
            }
            finally { CredentialLock.Release(); }
        }
        return credential;
    }

    internal static string ProductPurchaseUrl(string product, string token) =>
        $"{PurchasesUrl}/products/{Uri.EscapeDataString(product)}/tokens/{Uri.EscapeDataString(token)}";

    internal static async Task MapShopAsync(this WebApplication app)
    {
        var db = app.Services.GetRequiredService<NpgsqlDataSource>();
        var refunds = app.Services.GetRequiredService<ShopRefunds>();
        var products = app.Services.GetRequiredService<ShopProducts>();
        await using var setup = db.CreateCommand("""
            CREATE TABLE IF NOT EXISTS mote.ad_free_passes (
                receipt text PRIMARY KEY,
                player_id text NOT NULL REFERENCES mote.profiles(player_id) ON DELETE CASCADE,
                expires_at timestamptz NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ad_free_player_expiry ON mote.ad_free_passes(player_id, expires_at DESC);
            ALTER TABLE mote.ad_free_passes ADD COLUMN IF NOT EXISTS issued_at timestamptz;
            ALTER TABLE mote.ad_free_passes ADD COLUMN IF NOT EXISTS units integer NOT NULL DEFAULT 1;
            ALTER TABLE mote.ad_free_passes ADD COLUMN IF NOT EXISTS refunded_units integer NOT NULL DEFAULT 0;
            WITH history AS (
                SELECT receipt, expires_at, lag(expires_at) OVER (PARTITION BY player_id ORDER BY expires_at, receipt) AS previous
                FROM mote.ad_free_passes
            ), periods AS (
                SELECT *, extract(epoch FROM expires_at-previous) AS gap FROM history
            )
            UPDATE mote.ad_free_passes p SET
                units=CASE WHEN gap BETWEEN 2592000 AND 259200000 AND mod(gap,2592000)=0 THEN (gap/2592000)::int ELSE 1 END,
                issued_at=CASE WHEN gap BETWEEN 2592000 AND 259200000 AND mod(gap,2592000)=0
                    THEN previous - interval '720 hours' ELSE periods.expires_at - interval '720 hours' END
            FROM periods WHERE p.receipt=periods.receipt AND p.issued_at IS NULL;
            CREATE TABLE IF NOT EXISTS mote.shop_receipts (
                receipt text PRIMARY KEY,
                player_id text NOT NULL REFERENCES mote.profiles(player_id) ON DELETE CASCADE,
                product_id text NOT NULL
            );
            ALTER TABLE mote.shop_receipts ADD COLUMN IF NOT EXISTS revoked boolean NOT NULL DEFAULT false;
            CREATE INDEX IF NOT EXISTS shop_receipts_player ON mote.shop_receipts(player_id);
            ALTER TABLE mote.shop_receipts ADD COLUMN IF NOT EXISTS confirmation_id uuid;
            ALTER TABLE mote.shop_receipts ADD COLUMN IF NOT EXISTS confirmation_token bytea;
            ALTER TABLE mote.shop_receipts ADD COLUMN IF NOT EXISTS confirmation_due timestamptz;
            ALTER TABLE mote.shop_receipts ADD COLUMN IF NOT EXISTS confirmation_tracked boolean NOT NULL DEFAULT false;
            CREATE INDEX IF NOT EXISTS shop_confirmation_due ON mote.shop_receipts(confirmation_due) WHERE confirmation_token IS NOT NULL;
            CREATE TABLE IF NOT EXISTS mote.shop_refund_state (id boolean PRIMARY KEY DEFAULT true CHECK(id), checked_at timestamptz NOT NULL);
            CREATE TABLE IF NOT EXISTS mote.shop_partial_refunds (
                receipt text REFERENCES mote.shop_receipts(receipt) ON DELETE CASCADE,
                event_time bigint, quantity integer NOT NULL, PRIMARY KEY(receipt,event_time));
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
            await using var history = db.CreateCommand("""
                SELECT count(*) FROM mote.shop_receipts r LEFT JOIN mote.ad_free_passes p USING(receipt)
                WHERE r.player_id=$1 AND NOT r.revoked AND (p.receipt IS NULL OR p.units>p.refunded_units)
                """);
            history.Parameters.AddWithValue(player);
            return Results.Ok(new { purchaseCount = (long)(await history.ExecuteScalarAsync(ct))!,
                remainingSeconds = await Remaining(db, player, ct), ownedDecorations = await OwnedDecorations(db, player, ct) });
        });
        shop.MapGet("/pass", async (ClaimsPrincipal user, CancellationToken ct) =>
            Results.Ok(new { remainingSeconds = await Remaining(db, user.FindFirstValue("sub")!, ct) }));
        shop.MapPost("/google", async (Claim claim, ClaimsPrincipal user, IHttpClientFactory clients, SocialEncryption encryption, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(claim.Token) || claim.Token.Length > 4096) return Results.BadRequest();
            // Older clients omit the product ID and only sell the 30-day pass.
            string productId = claim.ProductId ?? ShopProducts.AdFreePass;
            var player = user.FindFirstValue("sub")!;
            var receipt = Hash(claim.Token);
            await using var known = db.CreateCommand("SELECT player_id, revoked, confirmation_tracked FROM mote.shop_receipts WHERE receipt=$1 AND product_id=$2");
            known.Parameters.AddWithValue(receipt);
            known.Parameters.AddWithValue(productId);
            await using (var rows = await known.ExecuteReaderAsync(ct))
            {
                if (await rows.ReadAsync(ct))
                {
                    if (rows.GetString(0) != player) return Results.Forbid();
                    if (rows.GetBoolean(1)) return Results.StatusCode(410);
                    bool needsTracking = !rows.GetBoolean(2);
                    await rows.DisposeAsync();
                    if (needsTracking)
                    {
                        var legacyId = Guid.NewGuid();
                        await using var track = db.CreateCommand("""
                            UPDATE mote.shop_receipts SET confirmation_id=$2,confirmation_token=$3,
                                confirmation_due=now()+interval '2 minutes',confirmation_tracked=true
                            WHERE receipt=$1 AND NOT confirmation_tracked AND NOT revoked
                            """);
                        track.Parameters.AddWithValue(receipt);
                        track.Parameters.AddWithValue(legacyId);
                        track.Parameters.AddWithValue(encryption.Seal("purchase", player, productId, legacyId, claim.Token));
                        if (await track.ExecuteNonQueryAsync(ct) > 0) refunds.Wake();
                    }
                    return Results.Ok(await Access(db, player, ct, newlyGranted: false));
                }
            }

            // New receipts need a supported server-side grant before the store may confirm them.
            var product = products.Find(productId);
            if (product == null) return Results.BadRequest();
            using var request = new HttpRequestMessage(HttpMethod.Get,
                ProductPurchaseUrl(productId, claim.Token));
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
            var confirmation = Guid.NewGuid();
            await using var record = new NpgsqlCommand("""
                INSERT INTO mote.shop_receipts(receipt, player_id, product_id, confirmation_id, confirmation_token, confirmation_due, confirmation_tracked)
                VALUES ($1,$2,$3,$4,$5,now()+interval '2 minutes',true)
                ON CONFLICT DO NOTHING
                """, connection, transaction);
            record.Parameters.AddWithValue(receipt);
            record.Parameters.AddWithValue(player);
            record.Parameters.AddWithValue(productId);
            record.Parameters.AddWithValue(confirmation);
            record.Parameters.AddWithValue(encryption.Seal("purchase", player, productId, confirmation, claim.Token));
            bool newlyGranted = await record.ExecuteNonQueryAsync(ct) == 1;
            if (!newlyGranted)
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
                INSERT INTO mote.ad_free_passes(receipt, player_id, expires_at, issued_at, units)
                VALUES ($1,$2,now(),now(),$3)
                """, connection, transaction);
                grant.Parameters.AddWithValue(receipt);
                grant.Parameters.AddWithValue(player);
                grant.Parameters.AddWithValue(quantity);
                await grant.ExecuteNonQueryAsync(ct);
                await RecalculatePasses(connection, transaction, player, ct);
            }
            await transaction.CommitAsync(ct);
            refunds.Wake();
            return Results.Ok(await Access(db, player, ct, newlyGranted));
        });
    }

    internal static async Task RecalculatePasses(NpgsqlConnection connection, NpgsqlTransaction transaction, string player, CancellationToken ct)
    {
        await using var update = new NpgsqlCommand("""
            WITH RECURSIVE eligible AS (
                SELECT p.receipt,p.issued_at,p.units-p.refunded_units AS units,
                    row_number() OVER (ORDER BY p.issued_at,p.expires_at,p.receipt) AS position
                FROM mote.ad_free_passes p JOIN mote.shop_receipts r USING(receipt)
                WHERE p.player_id=$1 AND NOT r.revoked AND p.units>p.refunded_units
            ), periods AS (
                SELECT receipt,position,issued_at + interval '720 hours' * units AS expires_at FROM eligible WHERE position=1
                UNION ALL
                SELECT e.receipt,e.position,greatest(e.issued_at,p.expires_at)+interval '720 hours' * e.units
                FROM eligible e JOIN periods p ON e.position=p.position+1
            )
            UPDATE mote.ad_free_passes a SET expires_at=p.expires_at FROM periods p WHERE p.receipt=a.receipt
            """, connection, transaction);
        update.Parameters.AddWithValue(player);
        await update.ExecuteNonQueryAsync(ct);
    }

    private static async Task<object> Access(NpgsqlDataSource db, string player, CancellationToken ct, bool newlyGranted) => new
    {
        newlyGranted,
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
            FROM mote.ad_free_passes p JOIN mote.shop_receipts r USING(receipt)
            WHERE p.player_id=$1 AND NOT r.revoked AND p.units>p.refunded_units
            """);
        cmd.Parameters.AddWithValue(player);
        return (long)(await cmd.ExecuteScalarAsync(ct))!;
    }
}
