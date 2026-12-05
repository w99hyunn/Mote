using System.Net.Http.Headers;
using System.Text.Json;
using Npgsql;

internal sealed class ShopRefunds(NpgsqlDataSource db, IHttpClientFactory clients, ILogger<ShopRefunds> logger)
    : BackgroundService
{
    private DateTimeOffset? lastChecked;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15));
        do
        {
            try { await Reconcile(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception error) { logger.LogWarning("Decoration refund reconciliation failed ({ErrorType})", error.GetType().Name); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task Reconcile(CancellationToken ct)
    {
        await using var grants = db.CreateCommand("SELECT EXISTS (SELECT 1 FROM mote.shop_decoration_grants)");
        if (await grants.ExecuteScalarAsync(ct) is not true) return;

        using var client = clients.CreateClient("PlayBilling");
        var bearer = await AdFreeShop.PlayBearer(ct);
        var checkedAt = DateTimeOffset.UtcNow;
        DateTimeOffset? start = lastChecked?.AddHours(-1);
        string? nextPage = null;
        do
        {
            var url = AdFreeShop.PurchasesUrl + "/voidedpurchases";
            if (nextPage != null) url += "?token=" + Uri.EscapeDataString(nextPage);
            else if (start is { } since && since > checkedAt.AddDays(-29))
                url += "?startTime=" + since.ToUnixTimeMilliseconds();
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            using var response = await client.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            using var page = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(ct));
            var body = page.RootElement;
            if (body.TryGetProperty("voidedPurchases", out var purchases))
            {
                foreach (var purchase in purchases.EnumerateArray())
                {
                    if (purchase.TryGetProperty("purchaseToken", out var token) && token.GetString() is { Length: > 0 } value)
                        await Revoke(AdFreeShop.Hash(value), ct);
                }
            }
            nextPage = body.TryGetProperty("tokenPagination", out var pagination) &&
                pagination.TryGetProperty("nextPageToken", out var next) ? next.GetString() : null;
        } while (!string.IsNullOrEmpty(nextPage));
        lastChecked = checkedAt;
    }

    private async Task Revoke(string receipt, CancellationToken ct)
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using var gate = new NpgsqlCommand("""
            SELECT p.player_id FROM mote.profiles p
            JOIN mote.shop_decoration_grants g ON g.player_id=p.player_id
            WHERE g.receipt=$1 FOR UPDATE OF p
            """, connection, transaction);
        gate.Parameters.AddWithValue(receipt);
        if (await gate.ExecuteScalarAsync(ct) == null) return;
        await using var revoke = new NpgsqlCommand("""
            UPDATE mote.shop_receipts r SET revoked=true
            FROM mote.shop_decoration_grants g
            WHERE r.receipt=$1 AND g.receipt=r.receipt AND NOT r.revoked
            RETURNING g.player_id, g.kind
            """, connection, transaction);
        revoke.Parameters.AddWithValue(receipt);
        string player, kind;
        await using (var rows = await revoke.ExecuteReaderAsync(ct))
        {
            if (!await rows.ReadAsync(ct)) return;
            player = rows.GetString(0);
            kind = rows.GetString(1);
        }
        await using var remove = new NpgsqlCommand("DELETE FROM mote.shop_decoration_grants WHERE receipt=$1", connection, transaction);
        remove.Parameters.AddWithValue(receipt);
        await remove.ExecuteNonQueryAsync(ct);
        await using var cleanup = new NpgsqlCommand("""
            UPDATE mote.planets SET revision=revision+1, items=COALESCE((
                SELECT jsonb_agg(item ORDER BY position) FROM jsonb_array_elements(items) WITH ORDINALITY AS list(item, position)
                WHERE item->>'Kind' <> $2
            ), '[]'::jsonb)
            WHERE owner=$1 AND NOT EXISTS (SELECT 1 FROM mote.shop_decoration_grants WHERE player_id=$1 AND kind=$2)
            """, connection, transaction);
        cleanup.Parameters.AddWithValue(player);
        cleanup.Parameters.AddWithValue(kind);
        await cleanup.ExecuteNonQueryAsync(ct);
        await transaction.CommitAsync(ct);
    }
}
