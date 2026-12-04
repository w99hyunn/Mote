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
            """);
        await setup.ExecuteNonQueryAsync();
        await encryption.Prepare(db, migrateExisting);
        var push = app.Services.GetRequiredService<DevicePush>();
        var routes = app.MapGroup("/api/planets/social").RequireAuthorization();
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
            if (peer == ctx.User.FindFirstValue("sub")) return Results.BadRequest();
            using var client = http.CreateClient("Friends");
            client.DefaultRequestHeaders.Authorization = System.Net.Http.Headers.AuthenticationHeaderValue.Parse(ctx.Request.Headers.Authorization.ToString());
            using var result = await client.PostAsJsonAsync("v1/relationships?withPresence=false&withProfile=false",
                new { type = "FRIEND", members = new[] { new { id = peer, role = "TARGET" } } }, ct);
            if (!result.IsSuccessStatusCode) return Results.StatusCode((int)result.StatusCode);
            var relation = await result.Content.ReadFromJsonAsync<Relationship>(ct);
            if (relation?.Type == "FRIEND_REQUEST")
            {
                await using var cmd = db.CreateCommand("""
                    WITH new_event AS (SELECT $1::text AS recipient, 'request/' || $2::text AS event, 'request' AS kind)
                    """ + DevicePush.QueueNewEvent);
                cmd.Parameters.AddWithValue(peer);
                cmd.Parameters.AddWithValue(relation.Id);
                if (await cmd.ExecuteNonQueryAsync(ct) > 0) push.Wake();
            }
            return Results.NoContent();
        });
        routes.MapGet("/inbox", async (HttpContext ctx, IHttpClientFactory http, CancellationToken ct) =>
        {
            var me = ctx.User.FindFirstValue("sub")!;
            var friends = await AllowedPeers(ctx, http, ct);
            await using var cmd = db.CreateCommand("""
                SELECT DISTINCT ON (peer) peer, seq, protected_body, sender, recipient, message_id FROM (
                    SELECT recipient AS peer, seq, protected_body, sender, recipient, message_id FROM mote.messages WHERE sender=$1 AND recipient=ANY($2)
                    UNION ALL
                    SELECT sender AS peer, seq, protected_body, sender, recipient, message_id FROM mote.messages WHERE recipient=$1 AND sender=ANY($2)
                ) AS mine ORDER BY peer, seq DESC
                """);
            cmd.Parameters.AddWithValue(me);
            cmd.Parameters.AddWithValue(friends.ToArray());
            var items = new List<object>();
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                items.Add(new { peer = reader.GetString(0), seq = reader.GetInt64(1), text = encryption.Open("messages", reader.GetString(3), reader.GetString(4), reader.GetGuid(5), reader.GetFieldValue<byte[]>(2)) });
            return Results.Ok(new { items });
        });
        routes.MapGet("/chat/{peer}", async (string peer, long? before, HttpContext ctx, IHttpClientFactory http, CancellationToken ct) =>
        {
            var me = ctx.User.FindFirstValue("sub")!;
            if (peer == me || !(await AllowedPeers(ctx, http, ct)).Contains(peer)) return Results.Forbid();
            await using var cmd = db.CreateCommand("""
                SELECT seq,sender,protected_body,message_id, (extract(epoch FROM sent_at)*1000)::bigint,protected_viewpoint FROM mote.messages
                WHERE least(sender,recipient)=least($1::text,$2::text) AND greatest(sender,recipient)=greatest($1,$2)
                  AND seq<$3 ORDER BY seq DESC LIMIT 50
                """);
            cmd.Parameters.AddWithValue(me); cmd.Parameters.AddWithValue(peer);
            cmd.Parameters.AddWithValue(before ?? long.MaxValue);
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
            if (peer == me || !(await AllowedPeers(ctx, http, ct)).Contains(peer)) return Results.Forbid();
            await using var cmd = db.CreateCommand("""
                WITH new_event AS (INSERT INTO mote.messages(sender,recipient,message_id,protected_body,protected_viewpoint) VALUES ($1,$2,$3,$4,$5)
                ON CONFLICT(sender,message_id) DO NOTHING RETURNING recipient, seq::text AS event, 'message' AS kind)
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

    private static async Task<HashSet<string>> AllowedPeers(HttpContext ctx, IHttpClientFactory factory, CancellationToken ct)
    {
        using var client = factory.CreateClient("Friends");
        client.DefaultRequestHeaders.Authorization = System.Net.Http.Headers.AuthenticationHeaderValue.Parse(ctx.Request.Headers.Authorization.ToString());
        var friends = new HashSet<string>();
        var blocked = new HashSet<string>();
        string me = ctx.User.FindFirstValue("sub")!;
        for (int offset = 0; ; offset += 25)
        {
            var list = await client.GetFromJsonAsync<Relationship[]>($"v1/relationships?limit=25&offset={offset}&withPresence=false&withProfile=false", ct);
            if (list == null) throw new InvalidOperationException("Missing relationship page.");
            foreach (var relation in list)
                foreach (var member in relation.Members.Where(member => member.Id != me))
                {
                    if (relation.Type == "FRIEND") friends.Add(member.Id);
                    if (relation.Type == "BLOCK") blocked.Add(member.Id);
                }
            if (list.Length < 25) { friends.ExceptWith(blocked); return friends; }
        }
    }
}
