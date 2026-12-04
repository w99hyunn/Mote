using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using FirebaseAdmin;
using FirebaseAdmin.Messaging;
using Npgsql;

internal sealed class DevicePush(NpgsqlDataSource db, SocialEncryption cipher,
    IConfiguration config, ILogger<DevicePush> log) : BackgroundService
{
    internal record Device(string Token, int? Options = null);
    private readonly SemaphoreSlim pending = new(0, 1);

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
            CREATE INDEX IF NOT EXISTS push_devices_player ON mote.push_devices(player);
            CREATE TABLE IF NOT EXISTS mote.push_queue (
                id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY, device uuid NOT NULL REFERENCES mote.push_devices ON DELETE CASCADE,
                player text NOT NULL, event text NOT NULL, kind text NOT NULL,
                due timestamptz NOT NULL DEFAULT now(), created timestamptz NOT NULL DEFAULT now(),
                UNIQUE(device,event));
            CREATE INDEX IF NOT EXISTS push_queue_due ON mote.push_queue(due);
            """);
        await schema.ExecuteNonQueryAsync();
        var routes = app.MapGroup("/api/planets/social/push").RequireAuthorization();
        routes.MapPut("/device", async (Device input, ClaimsPrincipal user, SocialEncryption cipher, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(input.Token) || input.Token.Length > 4096) return Results.BadRequest();
            if (input.Options is < 0 or > 63) return Results.BadRequest();
            var player = user.FindFirstValue("sub")!;
            var id = DeviceId(input.Token);
            await using var cmd = db.CreateCommand("""
                INSERT INTO mote.push_devices(id,player,token,options) VALUES ($1,$2,$3,$4)
                ON CONFLICT(id) DO UPDATE SET player=excluded.player,token=excluded.token,options=excluded.options
                """);
            cmd.Parameters.AddWithValue(id); cmd.Parameters.AddWithValue(player);
            cmd.Parameters.AddWithValue(cipher.Seal("device", player, "", id, input.Token));
            cmd.Parameters.AddWithValue(input.Options ?? 1);
            await cmd.ExecuteNonQueryAsync(ct);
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
        INSERT INTO mote.push_queue(device,player,event,kind)
        SELECT d.id,d.player,e.event,e.kind FROM new_event e JOIN mote.push_devices d ON d.player=e.recipient AND (d.options & 1)<>0
            AND (d.options & CASE e.kind WHEN 'message' THEN 8 WHEN 'request' THEN 16 WHEN 'note' THEN 32 END)=0
        ON CONFLICT DO NOTHING
        """;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        string? project = config["Firebase:ProjectId"];
        if (string.IsNullOrWhiteSpace(project)) return;
        FirebaseMessaging? messaging = null;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                messaging ??= FirebaseMessaging.GetMessaging(FirebaseApp.DefaultInstance ??
                    FirebaseApp.Create(new AppOptions { ProjectId = project, Credential =
                        await Google.Apis.Auth.OAuth2.GoogleCredential.GetApplicationDefaultAsync(ct) }));
                if (await Deliver(messaging, ct)) continue;
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            { log.LogWarning("Push delivery deferred ({ErrorType})", e.GetType().Name); }
            await pending.WaitAsync(TimeSpan.FromSeconds(30), ct);
        }
    }

    private async Task<bool> Deliver(FirebaseMessaging messaging, CancellationToken ct)
    {
        await using var lease = db.CreateCommand("""
            WITH next AS (SELECT id FROM mote.push_queue WHERE due<=now()
                ORDER BY due,id LIMIT 1 FOR UPDATE SKIP LOCKED)
            UPDATE mote.push_queue q SET due=now()+interval '2 minutes' FROM next,mote.push_devices d
            WHERE q.id=next.id AND d.id=q.device
            RETURNING q.id,q.device,q.player,d.player,d.token,q.kind,q.created,d.options,q.event
            """);
        await using var reader = await lease.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return false;
        long job = reader.GetInt64(0);
        Guid device = reader.GetGuid(1);
        string player = reader.GetString(2), owner = reader.GetString(3), kind = reader.GetString(5);
        var packet = reader.GetFieldValue<byte[]>(4);
        DateTime created = reader.GetDateTime(6);
        bool recent = created > DateTime.UtcNow.AddHours(-24);
        int options = reader.GetInt32(7);
        string eventId = reader.GetString(8);
        await reader.CloseAsync();
        bool invalid = false;
        int mute = kind switch { "message" => 8, "request" => 16, "note" => 32, _ => 0 };
        if (player == owner && recent && (options & 1) != 0 && mute != 0 && (options & mute) == 0)
        {
            var data = new Dictionary<string,string> { ["player"]=player, ["kind"]=kind, ["event"]=job.ToString() };
            string title = "Mote";
            string body = kind switch { "message" => "새 메시지가 왔어요.", "request" => "새 친구 요청이 왔어요.",
                "note" => "방명록에 새 글이 남겨졌어요.", _ => throw new InvalidOperationException("Unknown notification.") };
            if (kind == "message" && (options & 6) != 0 && long.TryParse(eventId, out long seq))
            {
                await using var preview = db.CreateCommand("""
                    SELECT p.handle, m.sender, m.message_id, m.protected_body FROM mote.messages m
                    JOIN mote.profiles p ON p.player_id=m.sender WHERE m.seq=$1 AND m.recipient=$2
                    """);
                preview.Parameters.AddWithValue(seq);
                preview.Parameters.AddWithValue(player);
                await using var row = await preview.ExecuteReaderAsync(ct);
                if (await row.ReadAsync(ct))
                {
                    if ((options & 2) != 0) data["sender"] = title = "@" + row.GetString(0);
                    if ((options & 4) != 0)
                    {
                        string text = cipher.Open("messages", row.GetString(1), player, row.GetGuid(2), row.GetFieldValue<byte[]>(3));
                        data["preview"] = body = string.Concat(text.EnumerateRunes().Take(120));
                    }
                }
            }
            var message = new FirebaseAdmin.Messaging.Message {
                Token = cipher.Open("device", player, "", device, packet),
                Android = new AndroidConfig { Priority = Priority.High, TimeToLive = TimeSpan.FromHours(1) },
                Apns = new ApnsConfig {
                    Headers = new Dictionary<string,string> {
                        ["apns-push-type"] = "alert", ["apns-priority"] = "10",
                        ["apns-expiration"] = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds().ToString()
                    },
                    Aps = new Aps { Sound = "default", Alert = new ApsAlert { Title = title, Body = body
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
            ? "DELETE FROM mote.push_devices WHERE id=$1 AND player=$2"
            : "DELETE FROM mote.push_queue WHERE id=$1");
        if (invalid) { done.Parameters.AddWithValue(device); done.Parameters.AddWithValue(owner); }
        else done.Parameters.AddWithValue(job);
        await done.ExecuteNonQueryAsync(ct);
        return true;
    }
}
