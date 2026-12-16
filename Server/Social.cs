using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;

internal static class Social
{
    internal record Handle(string Value, bool Initial = false);
    internal record Lookup(string[] PlayerIds);
    internal record Message(Guid Id, string Text, float[]? Viewpoint = null);
    internal record Profile(string PlayerId, string Handle, bool NeedsHandle = false);
    private record Member(string Id);
    private record Relationship(string Id, string Type, Member[] Members);
    private record Report(string Subject, string Kind, long? Reference, string? Reason = null);

    internal static async Task ReviewReports(NpgsqlDataSource db, SocialEncryption encryption, string[] args)
    {
        if (args.Contains("--moderation-list"))
        {
            await using var cmd = db.CreateCommand("""
                SELECT evidence_id, kind, created_at, reason FROM mote.moderation_reports
                WHERE reviewed_at IS NULL ORDER BY created_at LIMIT 100
                """);
            var pending = new List<object>();
            await using var row = await cmd.ExecuteReaderAsync();
            while (await row.ReadAsync())
                pending.Add(new { id = row.IsDBNull(0) ? (Guid?)null : row.GetGuid(0), kind = row.GetString(1),
                    createdAt = row.GetDateTime(2), reason = row.IsDBNull(3) ? null : row.GetString(3) });
            Console.WriteLine(JsonSerializer.Serialize(pending));
            return;
        }
        int read = Array.IndexOf(args, "--moderation-read");
        int resolve = Array.IndexOf(args, "--moderation-resolve");
        int index = Math.Max(read, resolve);
        if (index < 0 || index+1 >= args.Length || !Guid.TryParse(args[index+1], out var id))
            throw new ArgumentException("Supply a moderation report ID.");
        if (read >= 0)
        {
            await using var cmd = db.CreateCommand("""
                SELECT reporter,subject,kind,reference,protected_evidence,reviewed_at,decision,reason
                FROM mote.moderation_reports WHERE evidence_id=$1
                """);
            cmd.Parameters.AddWithValue(id);
            await using var row = await cmd.ExecuteReaderAsync();
            if (!await row.ReadAsync()) throw new InvalidOperationException("Report not found.");
            string reporter = row.GetString(0), subject = row.GetString(1);
            Console.WriteLine(JsonSerializer.Serialize(new { id, reporter, subject, kind = row.GetString(2), reference = row.GetInt64(3),
                evidence = encryption.Open("report", reporter, subject, id, row.GetFieldValue<byte[]>(4)),
                reviewedAt = row.IsDBNull(5) ? (DateTime?)null : row.GetDateTime(5), decision = row.IsDBNull(6) ? null : row.GetString(6),
                reason = row.IsDBNull(7) ? null : row.GetString(7) }));
            return;
        }
        if (index+2 >= args.Length || args[index+2] is not ("dismissed" or "actioned"))
            throw new ArgumentException("Supply a decision of dismissed or actioned.");
        await using var close = db.CreateCommand("""
            UPDATE mote.moderation_reports SET reviewed_at=now(),decision=$2 WHERE evidence_id=$1 AND reviewed_at IS NULL
            """);
        close.Parameters.AddWithValue(id);
        close.Parameters.AddWithValue(args[index+2]);
        if (await close.ExecuteNonQueryAsync() != 1) throw new InvalidOperationException("Report is unavailable or already reviewed.");
        Console.WriteLine("Report marked reviewed.");
    }

    internal static async Task MapSocialAsync(this WebApplication app, bool migrateExisting = false)
    {
        var encryption = app.Services.GetRequiredService<SocialEncryption>();
        var db = app.Services.GetRequiredService<NpgsqlDataSource>();
        await using var setup = db.CreateCommand("""
            CREATE SEQUENCE IF NOT EXISTS mote.handle_numbers;
            CREATE TABLE IF NOT EXISTS mote.profiles (
                player_id text PRIMARY KEY,
                handle text UNIQUE NOT NULL DEFAULT ('mote_' || nextval('mote.handle_numbers'))
            );
            ALTER TABLE mote.profiles ADD COLUMN IF NOT EXISTS needs_handle boolean NOT NULL DEFAULT false;
            INSERT INTO mote.profiles(player_id)
                SELECT owner FROM mote.planets p WHERE NOT EXISTS
                (SELECT 1 FROM mote.profiles s WHERE s.player_id=p.owner)
                AND NOT EXISTS (SELECT 1 FROM mote.withdrawals WHERE subject=sha256(convert_to(p.owner,'UTF8')))
                ON CONFLICT DO NOTHING;
            CREATE TABLE IF NOT EXISTS mote.messages (
                seq bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                sender text NOT NULL REFERENCES mote.profiles(player_id),
                recipient text NOT NULL REFERENCES mote.profiles(player_id),
                message_id uuid NOT NULL,
                body text NOT NULL,
                UNIQUE(sender, message_id)
            );
            ALTER TABLE mote.messages ADD COLUMN IF NOT EXISTS sent_at timestamptz;
            ALTER TABLE mote.messages ADD COLUMN IF NOT EXISTS protected_viewpoint bytea;
            ALTER TABLE mote.messages ALTER COLUMN sent_at SET DEFAULT CURRENT_TIMESTAMP;
            CREATE INDEX IF NOT EXISTS messages_pair_seq ON mote.messages
              (least(sender,recipient), greatest(sender,recipient), seq DESC);
            CREATE INDEX IF NOT EXISTS messages_recipient_sender_seq ON mote.messages(recipient,sender,seq DESC);
            CREATE TABLE IF NOT EXISTS mote.blocks (
                owner text REFERENCES mote.profiles(player_id) ON DELETE CASCADE,
                target text REFERENCES mote.profiles(player_id) ON DELETE CASCADE,
                PRIMARY KEY(owner,target), CHECK(owner<>target));
            CREATE INDEX IF NOT EXISTS blocks_target ON mote.blocks(target);
            CREATE TABLE IF NOT EXISTS mote.moderation_reports (
                reporter text REFERENCES mote.profiles(player_id) ON DELETE CASCADE,
                subject text REFERENCES mote.profiles(player_id) ON DELETE CASCADE,
                kind text NOT NULL, reference bigint NOT NULL, reason text, created_at timestamptz NOT NULL DEFAULT now(),
                PRIMARY KEY(reporter,subject,kind,reference));
            ALTER TABLE mote.moderation_reports ADD COLUMN IF NOT EXISTS reviewed_at timestamptz;
            ALTER TABLE mote.moderation_reports ADD COLUMN IF NOT EXISTS decision text;
            ALTER TABLE mote.moderation_reports ADD COLUMN IF NOT EXISTS evidence_id uuid;
            ALTER TABLE mote.moderation_reports ADD COLUMN IF NOT EXISTS protected_evidence bytea;
            ALTER TABLE mote.moderation_reports ADD COLUMN IF NOT EXISTS reason text;
            CREATE INDEX IF NOT EXISTS moderation_reports_pending ON mote.moderation_reports(created_at) WHERE reviewed_at IS NULL;
            CREATE UNIQUE INDEX IF NOT EXISTS moderation_reports_evidence ON mote.moderation_reports(evidence_id);
            """);
        await setup.ExecuteNonQueryAsync();
        await encryption.Prepare(db, migrateExisting);
        var push = app.Services.GetRequiredService<DevicePush>();
        var routes = app.MapGroup("/api/planets/social").RequireAuthorization();
        routes.MapGet("/blocks", async (ClaimsPrincipal user, CancellationToken ct) =>
            Results.Ok(new { playerIds = await LocalBlocks(db, user.FindFirstValue("sub")!, true, ct) }));
        routes.MapPut("/blocks/{peer}", (string peer, ClaimsPrincipal user, CancellationToken ct) =>
            ChangeBlock(db, user.FindFirstValue("sub")!, peer, true, ct));
        routes.MapDelete("/blocks/{peer}", (string peer, ClaimsPrincipal user, CancellationToken ct) =>
            ChangeBlock(db, user.FindFirstValue("sub")!, peer, false, ct));
        routes.MapPost("/reports", async (Report report, ClaimsPrincipal user, CancellationToken ct) =>
        {
            string me = user.FindFirstValue("sub")!;
            if (!ValidPeer(report.Subject, me) || report.Kind is not ("player" or "note" or "message") ||
                report.Reason is not (null or "harassment" or "hate" or "inappropriate_content" or "spam" or "personal_info" or "other") ||
                (report.Kind == "player" ? report.Reference is not (null or 0) : report.Reference is null or <= 0)) return Results.BadRequest();
            await using var read = db.CreateCommand("""
                SELECT handle,NULL::text,NULL::uuid,NULL::bytea FROM mote.profiles WHERE $3='player' AND player_id=$2
                UNION ALL SELECT NULL,owner,id,protected_body FROM mote.notes WHERE $3='note' AND seq=$4 AND author=$2
                UNION ALL SELECT NULL,recipient,message_id,protected_body FROM mote.messages
                    WHERE $3='message' AND seq=$4 AND sender=$2 AND recipient=$1
                """);
            read.Parameters.AddWithValue(me);
            read.Parameters.AddWithValue(report.Subject);
            read.Parameters.AddWithValue(report.Kind);
            read.Parameters.AddWithValue(report.Reference ?? 0L);
            string evidence;
            await using (var row = await read.ExecuteReaderAsync(ct))
            {
                if (!await row.ReadAsync(ct)) return Results.NotFound();
                evidence = report.Kind == "player" ? row.GetString(0) :
                    encryption.Open(report.Kind == "note" ? "notes" : "messages",
                        report.Subject, row.GetString(1), row.GetGuid(2), row.GetFieldValue<byte[]>(3));
            }
            var id = Guid.NewGuid();
            await using var save = db.CreateCommand("""
                INSERT INTO mote.moderation_reports(reporter,subject,kind,reference,evidence_id,protected_evidence,reason)
                VALUES ($1,$2,$3,$4,$5,$6,$7)
                ON CONFLICT (reporter,subject,kind,reference) DO UPDATE SET reason=excluded.reason
                WHERE moderation_reports.reason IS NULL AND excluded.reason IS NOT NULL AND moderation_reports.reviewed_at IS NULL
                """);
            save.Parameters.AddWithValue(me);
            save.Parameters.AddWithValue(report.Subject);
            save.Parameters.AddWithValue(report.Kind);
            save.Parameters.AddWithValue(report.Reference ?? 0L);
            save.Parameters.AddWithValue(id);
            save.Parameters.AddWithValue(encryption.Seal("report", me, report.Subject, id, evidence));
            save.Parameters.AddWithValue(NpgsqlTypes.NpgsqlDbType.Text, (object?)report.Reason ?? DBNull.Value);
            try { await save.ExecuteNonQueryAsync(ct); }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Results.NotFound(); }
            return Results.NoContent();
        });
        routes.MapGet("/me", async (ClaimsPrincipal user, CancellationToken ct) =>
            Results.Ok(await EnsureProfile(db, user.FindFirstValue("sub")!, ct)));
        routes.MapPut("/me", async (Handle input, ClaimsPrincipal user, CancellationToken ct) =>
        {
            var name = (input.Value ?? "").Trim().TrimStart('@').ToLowerInvariant();
            if (!Regex.IsMatch(name, @"\A[a-z0-9_]{3,12}\z") || name.StartsWith("mote_"))
                return Results.BadRequest();
            await using var cmd = db.CreateCommand("""
                INSERT INTO mote.profiles(player_id,handle) VALUES ($1,$2)
                ON CONFLICT(player_id) DO UPDATE SET handle=excluded.handle,needs_handle=false WHERE NOT $3 OR mote.profiles.needs_handle
                """);
            cmd.Parameters.AddWithValue(user.FindFirstValue("sub")!);
            cmd.Parameters.AddWithValue(name);
            cmd.Parameters.AddWithValue(input.Initial);
            try { await cmd.ExecuteNonQueryAsync(ct); }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
            { return Results.Conflict(); }
            if (input.Initial) return Results.Ok(await EnsureProfile(db, user.FindFirstValue("sub")!, ct));
            return Results.NoContent();
        });
        routes.MapGet("/search", async (string q, CancellationToken ct) =>
        {
            var term = q.Trim().TrimStart('@').ToLowerInvariant();
            if (!Regex.IsMatch(term, @"\A[a-z0-9_]{1,24}\z")) return Results.BadRequest();
            await using var cmd = db.CreateCommand("SELECT player_id,handle FROM mote.profiles WHERE starts_with(handle,$1) ORDER BY handle LIMIT 30");
            cmd.Parameters.AddWithValue(term);
            return Results.Ok(new { items = await Profiles(cmd, ct) });
        });
        routes.MapPost("/lookup", async (Lookup input, CancellationToken ct) =>
        {
            if (input.PlayerIds == null || input.PlayerIds.Length > 200) return Results.BadRequest();
            await using var cmd = db.CreateCommand("SELECT player_id,handle FROM mote.profiles WHERE player_id=ANY($1) ORDER BY handle");
            cmd.Parameters.AddWithValue(input.PlayerIds);
            return Results.Ok(new { items = await Profiles(cmd, ct) });
        });
        routes.MapPost("/request/{peer}", async (string peer, HttpContext ctx, IHttpClientFactory http, CancellationToken ct) =>
        {
            var player = ctx.User.FindFirstValue("sub")!;
            if (!ValidPeer(peer, player)) return Results.BadRequest();
            if (await IsLegacyBlocked(ctx, http, peer, ct)) return Results.Forbid();
            await using var connection = await db.OpenConnectionAsync(ct);
            await using var transaction = await connection.BeginTransactionAsync(ct);
            await using var gate = new NpgsqlCommand("SELECT mote.lock_active_players(ARRAY[$1,$2])", connection, transaction);
            gate.Parameters.AddWithValue(player);
            gate.Parameters.AddWithValue(peer);
            if (await gate.ExecuteScalarAsync(ct) is not true) return Results.NotFound();
            await using var blocked = new NpgsqlCommand("SELECT mote.is_blocked($1,$2)", connection, transaction);
            blocked.Parameters.AddWithValue(player);
            blocked.Parameters.AddWithValue(peer);
            if (await blocked.ExecuteScalarAsync(ct) is true) return Results.Forbid();
            using var client = http.CreateClient("Friends");
            client.DefaultRequestHeaders.Authorization = System.Net.Http.Headers.AuthenticationHeaderValue.Parse(ctx.Request.Headers.Authorization.ToString());
            using var result = await client.PostAsJsonAsync("v1/relationships?withPresence=false&withProfile=false",
                new { type = "FRIEND", members = new[] { new { id = peer, role = "TARGET" } } }, ct);
            if (!result.IsSuccessStatusCode) return Results.StatusCode((int)result.StatusCode);
            var relation = await result.Content.ReadFromJsonAsync<Relationship>(ct);
            if (relation?.Type == "FRIEND_REQUEST")
            {
                await using var cmd = new NpgsqlCommand("""
                    WITH new_event AS (SELECT $1::text AS recipient, 'request/' || $2::text AS event, 'request' AS kind, $3::text AS sender)
                    """ + DevicePush.QueueNewEvent, connection, transaction);
                cmd.Parameters.AddWithValue(peer);
                cmd.Parameters.AddWithValue(relation.Id);
                cmd.Parameters.AddWithValue(player);
                bool queued = await cmd.ExecuteNonQueryAsync(ct) > 0;
                await transaction.CommitAsync(ct);
                if (queued) push.Wake();
            }
            else await transaction.CommitAsync(ct);
            return Results.NoContent();
        });
        routes.MapGet("/inbox", async (HttpContext ctx, IHttpClientFactory http, CancellationToken ct) =>
        {
            var me = ctx.User.FindFirstValue("sub")!;
            var friends = await AllowedPeers(db, ctx, http, ct);
            await using var cmd = db.CreateCommand("""
                SELECT DISTINCT ON (peer) peer, seq, protected_body, sender, recipient, message_id, is_invitation FROM (
                    SELECT recipient AS peer, seq, protected_body, sender, recipient, message_id, protected_viewpoint IS NOT NULL AS is_invitation FROM mote.messages WHERE sender=$1 AND recipient=ANY($2)
                    UNION ALL
                    SELECT sender AS peer, seq, protected_body, sender, recipient, message_id, protected_viewpoint IS NOT NULL FROM mote.messages WHERE recipient=$1 AND sender=ANY($2)
                ) AS mine ORDER BY peer, seq DESC
                """);
            cmd.Parameters.AddWithValue(me);
            cmd.Parameters.AddWithValue(friends.ToArray());
            var items = new List<object>();
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                items.Add(new { peer = reader.GetString(0), seq = reader.GetInt64(1), invitation = reader.GetBoolean(6),
                    text = encryption.Open("messages", reader.GetString(3), reader.GetString(4), reader.GetGuid(5), reader.GetFieldValue<byte[]>(2)) });
            return Results.Ok(new { items });
        });
        routes.MapGet("/chat/{peer}", async (string peer, long? before, long? after, HttpContext ctx, IHttpClientFactory http, CancellationToken ct) =>
        {
            var me = ctx.User.FindFirstValue("sub")!;
            if (!ValidPeer(peer, me) || !(await AllowedPeers(db, ctx, http, ct)).Contains(peer)) return Results.Forbid();
            await using var cmd = db.CreateCommand("""
                SELECT seq,sender,protected_body,message_id, (extract(epoch FROM sent_at)*1000)::bigint,protected_viewpoint FROM mote.messages
                WHERE least(sender,recipient)=least($1::text,$2::text) AND greatest(sender,recipient)=greatest($1,$2)
                  AND seq<$3 AND seq>$4 ORDER BY seq DESC LIMIT 50
                """);
            cmd.Parameters.AddWithValue(me); cmd.Parameters.AddWithValue(peer);
            cmd.Parameters.AddWithValue(before ?? long.MaxValue);
            cmd.Parameters.AddWithValue(after ?? 0L);
            var items = new List<object>();
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                string sender = reader.GetString(1), recipient = sender == me ? peer : me;
                var id = reader.GetGuid(3);
                items.Add(new {
                    seq = reader.GetInt64(0), sender, id,
                    text = encryption.Open("messages", sender, recipient, id, reader.GetFieldValue<byte[]>(2)),
                    sentAt = reader.IsDBNull(4) ? (long?)null : reader.GetInt64(4),
                    viewpoint = reader.IsDBNull(5) ? null : JsonSerializer.Deserialize<float[]>(
                        encryption.Open("viewpoint", sender, recipient, id, reader.GetFieldValue<byte[]>(5)))
                });
            }
            items.Reverse();
            return Results.Ok(new { items });
        });
        routes.MapPost("/chat/{peer}", (string peer, Message message, HttpContext ctx, IHttpClientFactory http, CancellationToken ct) =>
            WriteMessage(peer, message with { Viewpoint = null }, ctx, http, ct));
        routes.MapPost("/chat/{peer}/invitation", (string peer, Message message, HttpContext ctx, IHttpClientFactory http, CancellationToken ct) =>
        {
            var pose = message.Viewpoint;
            if (pose is not { Length: 5 } || !pose.All(float.IsFinite) || pose[4] is < 0 or > 1)
                return Task.FromResult<IResult>(Results.BadRequest());
            float norm = pose[0]*pose[0] + pose[1]*pose[1] + pose[2]*pose[2] + pose[3]*pose[3];
            if (MathF.Abs(norm - 1f) > .001f) return Task.FromResult<IResult>(Results.BadRequest());
            return WriteMessage(peer, message with { Text = "별자리 초대장" }, ctx, http, ct);
        });

        async Task<IResult> WriteMessage(string peer, Message message, HttpContext ctx, IHttpClientFactory http, CancellationToken ct)
        {
            var me = ctx.User.FindFirstValue("sub")!;
            if (message.Id == Guid.Empty || string.IsNullOrWhiteSpace(message.Text) || message.Text.Length > 1000) return Results.BadRequest();
            if (!ValidPeer(peer, me) || !(await AllowedPeers(db, ctx, http, ct)).Contains(peer)) return Results.Forbid();
            await using var cmd = db.CreateCommand("""
                WITH new_event AS (INSERT INTO mote.messages(sender,recipient,message_id,protected_body,protected_viewpoint) VALUES ($1,$2,$3,$4,$5)
                ON CONFLICT(sender,message_id) DO NOTHING RETURNING recipient, seq::text AS event, 'message' AS kind, sender)
                """ + DevicePush.QueueNewEvent);
            cmd.Parameters.AddWithValue(me); cmd.Parameters.AddWithValue(peer);
            cmd.Parameters.AddWithValue(message.Id); cmd.Parameters.AddWithValue(encryption.Seal("messages", me, peer, message.Id, message.Text.Trim()));
            cmd.Parameters.AddWithValue(NpgsqlTypes.NpgsqlDbType.Bytea, message.Viewpoint == null ? (object)DBNull.Value :
                encryption.Seal("viewpoint", me, peer, message.Id, JsonSerializer.Serialize(message.Viewpoint)));
            if (await cmd.ExecuteNonQueryAsync(ct) > 0) push.Wake();
            return Results.NoContent();
        }
    }

    internal static async Task<Profile> EnsureProfile(NpgsqlDataSource db, string player, CancellationToken ct)
    {
        await using var existing = db.CreateCommand("SELECT handle,needs_handle FROM mote.profiles WHERE player_id=$1");
        existing.Parameters.AddWithValue(player);
        await using (var reader = await existing.ExecuteReaderAsync(ct))
            if (await reader.ReadAsync(ct)) return new Profile(player, reader.GetString(0), reader.GetBoolean(1));
        await using var cmd = db.CreateCommand("""
            INSERT INTO mote.profiles(player_id,needs_handle) VALUES ($1,true)
            ON CONFLICT(player_id) DO UPDATE SET player_id=excluded.player_id RETURNING handle,needs_handle
            """);
        cmd.Parameters.AddWithValue(player);
        await using var created = await cmd.ExecuteReaderAsync(ct);
        await created.ReadAsync(ct);
        return new Profile(player, created.GetString(0), created.GetBoolean(1));
    }

    private static async Task<List<Profile>> Profiles(NpgsqlCommand cmd, CancellationToken ct)
    {
        var profiles = new List<Profile>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) profiles.Add(new(reader.GetString(0), reader.GetString(1)));
        return profiles;
    }

    internal static bool ValidPeer(string? peer, string me) =>
        peer is { Length: > 0 and <= 128 } && peer != me && peer.All(char.IsAsciiLetterOrDigit);

    internal static async Task<bool> IsLegacyBlocked(HttpContext ctx, IHttpClientFactory factory, string peer, CancellationToken ct)
    {
        await foreach (var relation in Relationships(ctx, factory, ct))
            if (relation.Type == "BLOCK" && relation.Members.Any(member => member.Id == peer)) return true;
        return false;
    }

    private static async Task<string[]> LocalBlocks(NpgsqlDataSource db, string me, bool ownOnly, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("SELECT CASE WHEN owner=$1 THEN target ELSE owner END FROM mote.blocks WHERE owner=$1 OR (NOT $2 AND target=$1)");
        cmd.Parameters.AddWithValue(me);
        cmd.Parameters.AddWithValue(ownOnly);
        var result = new List<string>();
        await using var rows = await cmd.ExecuteReaderAsync(ct);
        while (await rows.ReadAsync(ct)) result.Add(rows.GetString(0));
        return result.ToArray();
    }

    private static async Task<IResult> ChangeBlock(NpgsqlDataSource db, string me, string peer, bool block, CancellationToken ct)
    {
        if (!ValidPeer(peer, me)) return Results.BadRequest();
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var transaction = await conn.BeginTransactionAsync(ct);
        await using var gate = new NpgsqlCommand("SELECT mote.lock_active_players(ARRAY[$1,$2])", conn, transaction);
        gate.Parameters.AddWithValue(me);
        gate.Parameters.AddWithValue(peer);
        if (await gate.ExecuteScalarAsync(ct) is not true) return Results.NotFound();
        await using var cmd = new NpgsqlCommand(block ? """
            INSERT INTO mote.blocks(owner,target) SELECT $1, player_id FROM mote.profiles WHERE player_id=$2 ON CONFLICT DO NOTHING;
            DELETE FROM mote.push_queue WHERE (player=$1 AND sender=$2) OR (player=$2 AND sender=$1);
            """ : "DELETE FROM mote.blocks WHERE owner=$1 AND target=$2", conn, transaction);
        cmd.Parameters.AddWithValue(me);
        cmd.Parameters.AddWithValue(peer);
        await cmd.ExecuteNonQueryAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async IAsyncEnumerable<Relationship> Relationships(HttpContext ctx, IHttpClientFactory factory,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        using var client = factory.CreateClient("Friends");
        client.DefaultRequestHeaders.Authorization = System.Net.Http.Headers.AuthenticationHeaderValue.Parse(ctx.Request.Headers.Authorization.ToString());
        for (int offset = 0; ; offset += 25)
        {
            var list = await client.GetFromJsonAsync<Relationship[]>($"v1/relationships?limit=25&offset={offset}&withPresence=false&withProfile=false", ct);
            if (list == null) throw new HttpRequestException("Friends returned no relationship page.");
            foreach (var relation in list) yield return relation;
            if (list.Length < 25) yield break;
        }
    }

    private static async Task<HashSet<string>> AllowedPeers(NpgsqlDataSource db, HttpContext ctx, IHttpClientFactory factory, CancellationToken ct)
    {
        var friends = new HashSet<string>();
        var blocked = new HashSet<string>();
        string me = ctx.User.FindFirstValue("sub")!;
        await foreach (var relation in Relationships(ctx, factory, ct))
            foreach (var member in relation.Members.Where(member => member.Id != me))
            {
                if (relation.Type == "FRIEND") friends.Add(member.Id);
                if (relation.Type == "BLOCK") blocked.Add(member.Id);
            }
        friends.ExceptWith(blocked);
        friends.ExceptWith(await LocalBlocks(db, me, false, ct));
        return friends;
    }
}
