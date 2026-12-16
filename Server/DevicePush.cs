using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using FirebaseAdmin;
using FirebaseAdmin.Messaging;
using Npgsql;

internal sealed class DevicePush(NpgsqlDataSource db, SocialEncryption cipher,
    IConfiguration config, ILogger<DevicePush> log) : BackgroundService
{
    internal record Device(string Token, int? Options = null, string? Locale = null);
    private record Delivery(byte[] Token, string Locale, string? Handle, string? Sender, Guid? MessageId, byte[]? Message);
    private readonly SemaphoreSlim pending = new(0, 1);
    private static readonly TimeSpan RecoveryInterval = TimeSpan.FromHours(6);

    internal void Wake()
    {
        lock (pending)
            if (pending.CurrentCount == 0) pending.Release();
    }

    internal static async Task MapAsync(WebApplication app)
    {
        var db = app.Services.GetRequiredService<NpgsqlDataSource>();
        await using var schema = db.CreateCommand("""
            CREATE TABLE IF NOT EXISTS mote.push_devices (
                id uuid PRIMARY KEY, player text NOT NULL, token bytea NOT NULL);
            ALTER TABLE mote.push_devices ADD COLUMN IF NOT EXISTS options integer NOT NULL DEFAULT 1;
            ALTER TABLE mote.push_devices ADD COLUMN IF NOT EXISTS locale text NOT NULL DEFAULT 'en';
            CREATE INDEX IF NOT EXISTS push_devices_player ON mote.push_devices(player);
            CREATE TABLE IF NOT EXISTS mote.push_queue (
                id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY, device uuid NOT NULL REFERENCES mote.push_devices ON DELETE CASCADE,
                player text NOT NULL, event text NOT NULL, kind text NOT NULL,
                due timestamptz NOT NULL DEFAULT now(), created timestamptz NOT NULL DEFAULT now(),
                UNIQUE(device,event));
            CREATE INDEX IF NOT EXISTS push_queue_due ON mote.push_queue(due);
            ALTER TABLE mote.push_queue ADD COLUMN IF NOT EXISTS sender text;
            """);
        await schema.ExecuteNonQueryAsync();
        var routes = app.MapGroup("/api/planets/social/push").RequireAuthorization();
        routes.MapPut("/device", async (Device input, ClaimsPrincipal user, SocialEncryption cipher, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(input.Token) || input.Token.Length > 4096) return Results.BadRequest();
            if (input.Options is < 0 or > 63) return Results.BadRequest();
            var player = user.FindFirstValue("sub")!;
            var id = DeviceId(input.Token);
            await using var conn = await db.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            await using var gate = new NpgsqlCommand("SELECT mote.lock_active_players(ARRAY[$1])", conn, tx);
            gate.Parameters.AddWithValue(player);
            if (await gate.ExecuteScalarAsync(ct) is not true) return Results.StatusCode(410);
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO mote.push_devices(id,player,token,options,locale)
                SELECT $1,$2,$3,$4,$5 WHERE EXISTS(SELECT 1 FROM mote.push_devices WHERE id=$1 AND player=$2)
                    OR (SELECT count(*) FROM mote.push_devices WHERE player=$2)<12
                ON CONFLICT(id) DO UPDATE SET player=excluded.player,token=excluded.token,options=excluded.options,locale=excluded.locale
                """, conn, tx);
            cmd.Parameters.AddWithValue(id); cmd.Parameters.AddWithValue(player);
            cmd.Parameters.AddWithValue(cipher.Seal("device", player, "", id, input.Token));
            cmd.Parameters.AddWithValue(input.Options ?? 1);
            cmd.Parameters.AddWithValue(input.Locale is "ko" or "ja" or "zh-Hans" or "zh-Hant" ? input.Locale : "en");
            if (await cmd.ExecuteNonQueryAsync(ct) == 0) return Results.StatusCode(429);
            await using var clean = new NpgsqlCommand("DELETE FROM mote.push_queue WHERE device=$1 AND player<>$2", conn, tx);
            clean.Parameters.AddWithValue(id);
            clean.Parameters.AddWithValue(player);
            await clean.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
            return Results.NoContent();
        });
        routes.MapPost("/device/remove", async (Device input, ClaimsPrincipal user, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(input.Token) || input.Token.Length > 4096) return Results.BadRequest();
            await using var cmd = db.CreateCommand("DELETE FROM mote.push_devices WHERE id=$1 AND player=$2");
            cmd.Parameters.AddWithValue(DeviceId(input.Token));
            cmd.Parameters.AddWithValue(user.FindFirstValue("sub")!);
            await cmd.ExecuteNonQueryAsync(ct);
            return Results.NoContent();
        });
    }

    private static Guid DeviceId(string token) =>
        new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(token)).AsSpan(0, 16));
    internal const string QueueNewEvent = """
        INSERT INTO mote.push_queue(device,player,event,kind,sender)
        SELECT d.id,d.player,e.event,e.kind,e.sender FROM new_event e JOIN mote.push_devices d ON d.player=e.recipient AND (d.options & 1)<>0
            AND (d.options & CASE e.kind WHEN 'message' THEN 8 WHEN 'request' THEN 16 WHEN 'note' THEN 32 END)=0
        WHERE NOT mote.is_blocked(e.sender,e.recipient)
        ON CONFLICT DO NOTHING
        """;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        string? project = config["Firebase:ProjectId"];
        if (string.IsNullOrWhiteSpace(project)) return;
        FirebaseMessaging? messaging = null;
        while (!ct.IsCancellationRequested)
        {
            TimeSpan delay;
            try
            {
                messaging ??= FirebaseMessaging.GetMessaging(FirebaseApp.DefaultInstance ??
                    FirebaseApp.Create(new AppOptions { ProjectId = project, Credential =
                        await Google.Apis.Auth.OAuth2.GoogleCredential.GetApplicationDefaultAsync(ct) }));
                if (await Deliver(messaging, ct)) continue;
                // A leased or failed job may become eligible without a new enqueue.
                await using var next = db.CreateCommand("SELECT min(due) - now() FROM mote.push_queue");
                delay = await next.ExecuteScalarAsync(ct) is TimeSpan due && due < RecoveryInterval
                    ? TimeSpan.FromSeconds(Math.Max(1, due.TotalSeconds))
                    : RecoveryInterval;
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("Push delivery deferred ({ErrorType})", e.GetType().Name);
                delay = TimeSpan.FromMinutes(2);
            }
            await pending.WaitAsync(delay, ct);
        }
    }

    private async Task<bool> Deliver(FirebaseMessaging messaging, CancellationToken ct)
    {
        await using var lease = db.CreateCommand("""
            WITH next AS (SELECT id FROM mote.push_queue WHERE due<=now()
                ORDER BY due,id LIMIT 1 FOR UPDATE SKIP LOCKED)
            UPDATE mote.push_queue q SET due=now()+interval '2 minutes' FROM next WHERE q.id=next.id
            RETURNING q.id,q.device,q.player,q.kind,q.created,q.event,q.sender
            """);
        await using var reader = await lease.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return false;
        long job = reader.GetInt64(0);
        Guid device = reader.GetGuid(1);
        string player = reader.GetString(2), kind = reader.GetString(3);
        DateTime created = reader.GetDateTime(4);
        string reference = reader.GetString(5);
        string? peer = reader.IsDBNull(6) ? null : reader.GetString(6);
        await reader.CloseAsync();
        bool invalid = false;
        int mute = kind switch { "message" => 8, "request" => 16, "note" => 32, _ => 0 };
        Delivery? delivery = mute != 0 && created > DateTime.UtcNow.AddHours(-24)
            ? await ReadDelivery(job, mute, ct) : null;
        if (delivery != null)
        {
            string body = Notice(delivery.Locale, kind);
            var data = new Dictionary<string,string> { ["player"]=player, ["kind"]=kind, ["event"]=job.ToString(), ["body"]=body };
            if (kind == "message" && peer != null)
            {
                data["peer"] = peer;
                data["seq"] = reference;
            }
            else if (kind == "note" && reference.StartsWith("note/", StringComparison.Ordinal))
                data["seq"] = reference[5..];
            string title = "Mote";
            string preview = body;
            if (delivery.Handle is string handle) data["sender"] = title = "@" + handle;
            if (delivery.Message is { } content && delivery.MessageId is Guid messageId)
                data["preview"] = preview = string.Concat(cipher.Open("messages", delivery.Sender!, player, messageId, content).EnumerateRunes().Take(120));
            var message = new FirebaseAdmin.Messaging.Message {
                Token = cipher.Open("device", player, "", device, delivery.Token),
                Android = new AndroidConfig { Priority = Priority.High, TimeToLive = TimeSpan.FromHours(1) },
                Apns = new ApnsConfig {
                    Headers = new Dictionary<string,string> {
                        ["apns-push-type"] = "alert", ["apns-priority"] = "10",
                        ["apns-expiration"] = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds().ToString()
                    },
                    Aps = new Aps { Sound = "default", Alert = new ApsAlert { Title = title, Body = preview
                    } }
                },
                Data = data
            };
            var sendStarted = DateTime.UtcNow;
            try
            {
                await messaging.SendAsync(message, ct);
                log.LogInformation("FCM accepted {Kind} push. Queue to send: {QueueMs} ms, FCM request: {SendMs} ms",
                    kind, (long)(sendStarted - created).TotalMilliseconds, (long)(DateTime.UtcNow - sendStarted).TotalMilliseconds);
            }
            catch (FirebaseMessagingException e) when (e.MessagingErrorCode is
                MessagingErrorCode.Unregistered or MessagingErrorCode.SenderIdMismatch)
            {
                invalid = true;
                log.LogInformation("Removing unusable push registration ({Code})", e.MessagingErrorCode);
            }
            catch (FirebaseMessagingException e)
            {
                // The lease schedules this job's retry. Other devices can be served immediately.
                log.LogWarning("FCM deferred {Kind} push ({Code}, {ApiError})", kind, e.MessagingErrorCode, e.ErrorCode);
                return true;
            }
        }
        await using var done = db.CreateCommand(invalid
            ? "DELETE FROM mote.push_devices WHERE id=$1 AND player=$2 AND token=$3"
            : "DELETE FROM mote.push_queue WHERE id=$1");
        if (invalid) { done.Parameters.AddWithValue(device); done.Parameters.AddWithValue(player); done.Parameters.AddWithValue(delivery!.Token); }
        else done.Parameters.AddWithValue(job);
        await done.ExecuteNonQueryAsync(ct);
        return true;
    }

    private async Task<Delivery?> ReadDelivery(long job, int mute, CancellationToken ct)
    {
        await using var check = db.CreateCommand("""
            SELECT d.token,d.locale,CASE WHEN (d.options & 2)<>0 THEN p.handle END,m.sender,m.message_id,
                CASE WHEN (d.options & 4)<>0 THEN m.protected_body END
            FROM mote.push_queue q JOIN mote.push_devices d ON d.id=q.device AND d.player=q.player
            LEFT JOIN mote.messages m ON q.kind='message' AND m.seq=substring(q.event FROM '^[0-9]+$')::bigint
                AND m.sender=q.sender AND m.recipient=q.player
            LEFT JOIN mote.profiles p ON p.player_id=m.sender
            WHERE q.id=$1 AND q.sender IS NOT NULL AND NOT mote.is_blocked(q.sender,q.player)
                AND (d.options & 1)<>0 AND (d.options & $2)=0 AND
                (q.kind='request' OR m.seq IS NOT NULL OR
                (q.kind='note' AND EXISTS (SELECT 1 FROM mote.notes n
                    WHERE n.seq=substring(q.event FROM '^note/([0-9]+)$')::bigint AND n.author=q.sender AND n.owner=q.player)))
            """);
        check.Parameters.AddWithValue(job);
        check.Parameters.AddWithValue(mute);
        await using var row = await check.ExecuteReaderAsync(ct);
        if (!await row.ReadAsync(ct)) return null;
        return new Delivery(row.GetFieldValue<byte[]>(0), row.GetString(1), row.IsDBNull(2) ? null : row.GetString(2),
            row.IsDBNull(3) ? null : row.GetString(3), row.IsDBNull(4) ? null : row.GetGuid(4),
            row.IsDBNull(5) ? null : row.GetFieldValue<byte[]>(5));
    }

    private static string Notice(string locale, string kind) => (locale, kind) switch
    {
        ("ko", "message") => "새 메시지가 왔어요.", ("ko", "request") => "새 친구 요청이 왔어요.", ("ko", _) => "방명록에 새 글이 남겨졌어요.",
        ("ja", "message") => "新しいメッセージが届きました。", ("ja", "request") => "新しいフレンド申請が届きました。", ("ja", _) => "ゲストブックに新しい投稿があります。",
        ("zh-Hans", "message") => "你有一条新消息。", ("zh-Hans", "request") => "你有一个新的好友请求。", ("zh-Hans", _) => "留言簿有新留言。",
        ("zh-Hant", "message") => "你有一則新訊息。", ("zh-Hant", "request") => "你有一個新的好友邀請。", ("zh-Hant", _) => "留言簿有新留言。",
        (_, "message") => "You have a new message.", (_, "request") => "You have a new friend request.", _ => "You have a new guestbook entry."
    };
}
