using System.Net.Http.Headers;
using System.Text.Json;
using Npgsql;

internal sealed class ShopRefunds(NpgsqlDataSource db, IHttpClientFactory clients, SocialEncryption encryption, ILogger<ShopRefunds> logger)
    : BackgroundService
{
    private readonly SemaphoreSlim pending = new(0, 1);
    private static readonly TimeSpan RecoveryInterval = TimeSpan.FromHours(6);
    private DateTimeOffset? lastChecked;
    private DateTimeOffset nextCheckpoint;

    internal void Wake()
    {
        lock (pending)
            if (pending.CurrentCount == 0) pending.Release();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var nextConfirmation = DateTimeOffset.MinValue;
        var nextRefundCheck = DateTimeOffset.MinValue;
        bool hasGrants = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            if (DateTimeOffset.UtcNow >= nextConfirmation)
            {
                try
                {
                    await ConfirmPurchases(stoppingToken);
                    await using var schedule = db.CreateCommand("""
                        SELECT min(confirmation_due) - now(),
                               EXISTS (SELECT 1 FROM mote.shop_receipts WHERE NOT revoked)
                        FROM mote.shop_receipts WHERE NOT revoked AND confirmation_token IS NOT NULL
                        """);
                    await using var row = await schedule.ExecuteReaderAsync(stoppingToken);
                    await row.ReadAsync(stoppingToken);
                    hasGrants = row.GetBoolean(1);
                    // Recover missed in-process signals even when no jobs are scheduled.
                    var delay = row.IsDBNull(0) ? RecoveryInterval : row.GetTimeSpan(0);
                    if (delay > RecoveryInterval) delay = RecoveryInterval;
                    if (delay < TimeSpan.FromSeconds(1)) delay = TimeSpan.FromSeconds(1);
                    nextConfirmation = DateTimeOffset.UtcNow + delay;
                }
                catch (Exception error) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning("Play purchase confirmation deferred ({ErrorType})", error.GetType().Name);
                    nextConfirmation = DateTimeOffset.UtcNow.AddMinutes(2);
                }
            }
            if (hasGrants && DateTimeOffset.UtcNow >= nextRefundCheck)
            {
                nextRefundCheck = DateTimeOffset.UtcNow.AddMinutes(15);
                try { await Reconcile(stoppingToken); }
                catch (Exception error) when (!stoppingToken.IsCancellationRequested)
                { logger.LogWarning("Play refund reconciliation failed ({ErrorType})", error.GetType().Name); }
            }
            var next = hasGrants && nextRefundCheck < nextConfirmation ? nextRefundCheck : nextConfirmation;
            var wait = next - DateTimeOffset.UtcNow;
            if (wait > TimeSpan.Zero && await pending.WaitAsync(wait, stoppingToken))
                nextConfirmation = DateTimeOffset.MinValue;
        }
    }

    private async Task ConfirmPurchases(CancellationToken ct)
    {
        var orders = new List<(string Receipt, string Player, string Product, Guid Id, byte[] Token)>();
        await using var lease = db.CreateCommand("""
            WITH due AS (SELECT receipt FROM mote.shop_receipts WHERE NOT revoked AND confirmation_token IS NOT NULL
                AND confirmation_due<=now() ORDER BY confirmation_due LIMIT 12 FOR UPDATE SKIP LOCKED)
            UPDATE mote.shop_receipts r SET confirmation_due=now()+interval '2 minutes' FROM due WHERE r.receipt=due.receipt
            RETURNING r.receipt,r.player_id,r.product_id,r.confirmation_id,r.confirmation_token
            """);
        await using (var rows = await lease.ExecuteReaderAsync(ct))
            while (await rows.ReadAsync(ct)) orders.Add((rows.GetString(0), rows.GetString(1), rows.GetString(2), rows.GetGuid(3), rows.GetFieldValue<byte[]>(4)));
        if (orders.Count == 0) return;
        using var client = clients.CreateClient("PlayBilling");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await AdFreeShop.PlayBearer(ct));
        foreach (var order in orders)
        {
            string token = encryption.Open("purchase", order.Player, order.Product, order.Id, order.Token);
            string url = AdFreeShop.ProductPurchaseUrl(order.Product, token);
            using var read = await client.GetAsync(url, ct);
            if (!read.IsSuccessStatusCode) continue;
            using var json = JsonDocument.Parse(await read.Content.ReadAsStreamAsync(ct));
            var purchase = json.RootElement;
            int state = purchase.GetProperty("purchaseState").GetInt32();
            if (state == 1)
            {
                await Revoke(order.Receipt, null, null, ct);
                continue;
            }
            if (state != 0) continue;
            bool consume = order.Product == ShopProducts.AdFreePass;
            if (purchase.GetProperty(consume ? "consumptionState" : "acknowledgementState").GetInt32() != 1)
            {
                using var action = new HttpRequestMessage(HttpMethod.Post, url + (consume ? ":consume" : ":acknowledge"));
                if (!consume) action.Content = System.Net.Http.Json.JsonContent.Create(new { });
                using var confirmed = await client.SendAsync(action, ct);
                if (!confirmed.IsSuccessStatusCode) continue;
            }
            await using var done = db.CreateCommand("UPDATE mote.shop_receipts SET confirmation_id=NULL,confirmation_token=NULL,confirmation_due=NULL WHERE receipt=$1 AND confirmation_id=$2");
            done.Parameters.AddWithValue(order.Receipt);
            done.Parameters.AddWithValue(order.Id);
            await done.ExecuteNonQueryAsync(ct);
        }
    }

    private async Task Reconcile(CancellationToken ct)
    {
        using var client = clients.CreateClient("PlayBilling");
        var bearer = await AdFreeShop.PlayBearer(ct);
        var checkedAt = DateTimeOffset.UtcNow;
        if (lastChecked == null)
        {
            await using var cursor = db.CreateCommand("SELECT checked_at FROM mote.shop_refund_state WHERE id");
            if (await cursor.ExecuteScalarAsync(ct) is DateTime previous)
                lastChecked = new DateTimeOffset(previous);
        }
        DateTimeOffset? start = lastChecked?.AddHours(-1);
        if (start < checkedAt.AddDays(-29)) logger.LogWarning("Play refund cursor exceeds the provider lookback; older orders require reconciliation");
        string? nextPage = null;
        do
        {
            var url = AdFreeShop.PurchasesUrl + "/voidedpurchases?includeQuantityBasedPartialRefund=true";
            if (nextPage != null) url += "&token=" + Uri.EscapeDataString(nextPage);
            else if (start is { } since && since > checkedAt.AddDays(-29))
                url += "&startTime=" + since.ToUnixTimeMilliseconds();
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
                    if (!purchase.TryGetProperty("purchaseToken", out var token) || token.GetString() is not { Length: > 0 } value) continue;
                    int? quantity = purchase.TryGetProperty("voidedQuantity", out var units) ? units.GetInt32() : null;
                    long? time = purchase.TryGetProperty("voidedTimeMillis", out var when) && long.TryParse(when.GetString(), out var instant) ? instant : null;
                    if (quantity is > 0 && time == null) throw new JsonException("Partial refund has no event timestamp.");
                    await Revoke(AdFreeShop.Hash(value), quantity, time, ct);
                }
            }
            nextPage = body.TryGetProperty("tokenPagination", out var pagination) &&
                pagination.TryGetProperty("nextPageToken", out var next) ? next.GetString() : null;
        } while (!string.IsNullOrEmpty(nextPage));
        // Replaying from the durable cursor after restart is safe. Revoke is idempotent.
        if (checkedAt < nextCheckpoint)
        {
            lastChecked = checkedAt;
            return;
        }
        await using var save = db.CreateCommand("""
            INSERT INTO mote.shop_refund_state(checked_at) VALUES ($1)
            ON CONFLICT(id) DO UPDATE SET checked_at=greatest(mote.shop_refund_state.checked_at,excluded.checked_at)
            """);
        save.Parameters.AddWithValue(checkedAt);
        await save.ExecuteNonQueryAsync(ct);
        lastChecked = checkedAt;
        nextCheckpoint = checkedAt + RecoveryInterval;
    }

    private async Task Revoke(string receipt, int? quantity, long? time, CancellationToken ct)
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using var gate = new NpgsqlCommand("""
            SELECT p.player_id FROM mote.profiles p
            JOIN mote.shop_receipts r ON r.player_id=p.player_id
            WHERE r.receipt=$1 AND NOT r.revoked FOR UPDATE OF p
            """, connection, transaction);
        gate.Parameters.AddWithValue(receipt);
        if (await gate.ExecuteScalarAsync(ct) is not string owner) return;
        if (quantity is > 0 && time is long eventTime)
        {
            await using var partial = new NpgsqlCommand("""
                INSERT INTO mote.shop_partial_refunds(receipt,event_time,quantity) VALUES ($1,$2,$3)
                ON CONFLICT(receipt,event_time) DO UPDATE SET quantity=greatest(mote.shop_partial_refunds.quantity,excluded.quantity);
                UPDATE mote.ad_free_passes SET refunded_units=least(units,
                    (SELECT sum(quantity) FROM mote.shop_partial_refunds WHERE receipt=$1)) WHERE receipt=$1;
                """, connection, transaction);
            partial.Parameters.AddWithValue(receipt);
            partial.Parameters.AddWithValue(eventTime);
            partial.Parameters.AddWithValue(quantity.Value);
            await partial.ExecuteNonQueryAsync(ct);
            await AdFreeShop.RecalculatePasses(connection, transaction, owner, ct);
            await transaction.CommitAsync(ct);
            return;
        }
        await using var revoke = new NpgsqlCommand("""
            UPDATE mote.shop_receipts r SET revoked=true,confirmation_id=NULL,confirmation_token=NULL,confirmation_due=NULL
            WHERE r.receipt=$1 AND NOT r.revoked
            RETURNING (SELECT kind FROM mote.shop_decoration_grants WHERE receipt=r.receipt)
            """, connection, transaction);
        revoke.Parameters.AddWithValue(receipt);
        var kind = await revoke.ExecuteScalarAsync(ct);
        if (kind is not string)
        {
            await AdFreeShop.RecalculatePasses(connection, transaction, owner, ct);
            await transaction.CommitAsync(ct);
            return;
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
        cleanup.Parameters.AddWithValue(owner);
        cleanup.Parameters.AddWithValue(kind);
        await cleanup.ExecuteNonQueryAsync(ct);
        await transaction.CommitAsync(ct);
    }
}
