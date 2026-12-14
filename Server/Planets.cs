using System.Security.Claims;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

internal static class Planets
{
    private const int MaxItems = 256;
    internal record Item(string Kind, float X, float Y, float Z, string? GiftFrom = null, int Yaw = 0, Guid? Id = null);
    internal record Gift(int Revision, int Slot);
    internal record Layout(int Revision, Item[] Items, int? Sky = null, int? Terrain = null, int? Grass = null);
    internal record Note(string Id, string Text, string? PlaceId = null);

    internal static async Task MapPlanetsAsync(this WebApplication app)
    {
        var data = app.Services.GetRequiredService<NpgsqlDataSource>();
        await using (var db = await data.OpenConnectionAsync())
        await using (var transaction = await db.BeginTransactionAsync())
        {
            await using var schema = new NpgsqlCommand("""
                SELECT pg_advisory_xact_lock(935741, 1);
                CREATE SCHEMA IF NOT EXISTS mote;
                CREATE TABLE IF NOT EXISTS mote.withdrawals (subject bytea PRIMARY KEY, completed boolean NOT NULL DEFAULT false);
                CREATE TABLE IF NOT EXISTS mote.planets (
                    owner text PRIMARY KEY,
                    revision integer NOT NULL DEFAULT 0,
                    items jsonb NOT NULL DEFAULT '[]'::jsonb
                );
                ALTER TABLE mote.planets ADD COLUMN IF NOT EXISTS sky integer NOT NULL DEFAULT 0;
                ALTER TABLE mote.planets ADD COLUMN IF NOT EXISTS terrain integer NOT NULL DEFAULT 0;
                ALTER TABLE mote.planets ADD COLUMN IF NOT EXISTS grass integer NOT NULL DEFAULT 0;
                CREATE TABLE IF NOT EXISTS mote.notes (
                    seq bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                    owner text NOT NULL REFERENCES mote.planets(owner) ON DELETE CASCADE,
                    author text NOT NULL,
                    id uuid NOT NULL,
                    body text NOT NULL,
                    UNIQUE (owner, author, id)
                );
                CREATE INDEX IF NOT EXISTS notes_owner_seq ON mote.notes(owner, seq DESC);
                ALTER TABLE mote.notes ADD COLUMN IF NOT EXISTS place jsonb;
                UPDATE mote.planets p SET revision=revision+1, items=(
                    SELECT jsonb_agg(CASE WHEN item->>'Id' IS NULL OR duplicate>1
                        THEN item || jsonb_build_object('Id',gen_random_uuid()) ELSE item END ORDER BY ord)
                    FROM (SELECT item,ord,row_number() OVER (PARTITION BY item->>'Id' ORDER BY ord) AS duplicate
                        FROM jsonb_array_elements(p.items) WITH ORDINALITY AS a(item,ord)) numbered
                ) WHERE jsonb_array_length(items) <> (SELECT count(DISTINCT item->>'Id') FROM jsonb_array_elements(p.items) item);
                """, db, transaction);
            await schema.ExecuteNonQueryAsync();
            await transaction.CommitAsync();
        }
        var routes = app.MapGroup("/api/planets").RequireAuthorization();
        routes.MapGet("/{id}", Read);
        routes.MapPut("/me/layout", Save).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(512 * 1024));
        routes.MapGet("/{id}/notes", ReadNotes);
        routes.MapPost("/{id}/notes", Write);
        routes.MapDelete("/me/notes/{seq:long}", DeleteNote);
        routes.MapPost("/{id}/gifts", LeaveGift);
    }

    private static async Task<IResult> Read(string id, ClaimsPrincipal user, NpgsqlDataSource data, SocialEncryption encryption, CancellationToken ct)
    {
        await using var db = await data.OpenConnectionAsync(ct);
        if (id == user.FindFirstValue("sub"))
        {
            await using var ensure = new NpgsqlCommand("""
                INSERT INTO mote.planets(owner) SELECT $1 WHERE NOT EXISTS(SELECT 1 FROM mote.planets WHERE owner=$1)
                ON CONFLICT DO NOTHING
                """, db);
            ensure.Parameters.Add(new NpgsqlParameter<string> { TypedValue = id });
            await ensure.ExecuteNonQueryAsync(ct);
        }
        else
        {
            await using var ensure = new NpgsqlCommand("""
                INSERT INTO mote.planets(owner)
                SELECT player_id FROM mote.profiles WHERE player_id=$1
                    AND NOT EXISTS (SELECT 1 FROM mote.planets WHERE owner=$1) ON CONFLICT DO NOTHING
                """, db);
            ensure.Parameters.AddWithValue(id);
            await ensure.ExecuteNonQueryAsync(ct);
        }
        await using var cmd = new NpgsqlCommand("""
            SELECT revision, items, (
                SELECT COALESCE(jsonb_agg(to_jsonb(n) ORDER BY n.seq DESC), '[]'::jsonb)
                FROM (SELECT note.seq, note.id, note.author, profile.handle, note.place, encode(note.protected_body,'base64') AS cipher
                      FROM mote.notes note LEFT JOIN mote.profiles profile ON profile.player_id=note.author
                      WHERE note.owner=$1 AND NOT mote.is_blocked($2,note.author)
                          AND NOT EXISTS (SELECT 1 FROM mote.withdrawals WHERE subject=sha256(convert_to(note.author,'UTF8')))
                      ORDER BY note.seq DESC LIMIT 30) n
            ) AS notes, sky, terrain, grass FROM mote.planets WHERE owner=$1
                AND NOT EXISTS (SELECT 1 FROM mote.withdrawals WHERE subject=sha256(convert_to($1,'UTF8')))
            """, db);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = id });
        cmd.Parameters.AddWithValue(user.FindFirstValue("sub")!);
        await using var row = await cmd.ExecuteReaderAsync(ct);
        if (!await row.ReadAsync(ct)) return Results.NotFound();
        return Results.Ok(new { owner = id, revision = row.GetInt32(0), sky = row.GetInt32(3), terrain = row.GetInt32(4), grass = row.GetInt32(5),
            items = JsonSerializer.Deserialize<Item[]>(row.GetString(1)),
            notes = DecodeNotes(id, row.GetString(2), encryption) });
    }

    private static object[] DecodeNotes(string owner, string json, SocialEncryption encryption) =>
        JsonSerializer.Deserialize<JsonElement>(json).EnumerateArray().Select(note => (object)new {
                seq = note.GetProperty("seq").GetInt64(), id = note.GetProperty("id").GetGuid(), author = note.GetProperty("author").GetString(),
                authorHandle = note.GetProperty("handle").GetString(),
                place = note.GetProperty("place").Deserialize<Item>(),
                text = encryption.Open("notes", note.GetProperty("author").GetString()!, owner, note.GetProperty("id").GetGuid(), Convert.FromBase64String(note.GetProperty("cipher").GetString()!)) }).ToArray();

    private static async Task<IResult> ReadNotes(string id, long? before, ClaimsPrincipal user, NpgsqlDataSource data, SocialEncryption encryption, CancellationToken ct)
    {
        if (before is <= 0 || id.Length > 128) return Results.BadRequest();
        await using var cmd = data.CreateCommand("""
            SELECT COALESCE(jsonb_agg(to_jsonb(n) ORDER BY n.seq DESC), '[]'::jsonb)
            FROM (SELECT note.seq,note.id,note.author,profile.handle,note.place,encode(note.protected_body,'base64') AS cipher
                FROM mote.notes note LEFT JOIN mote.profiles profile ON profile.player_id=note.author
                WHERE note.owner=$1 AND note.seq<$2 AND NOT mote.is_blocked($3,note.author)
                    AND NOT EXISTS (SELECT 1 FROM mote.withdrawals WHERE subject IN
                        (sha256(convert_to(note.author,'UTF8')),sha256(convert_to(note.owner,'UTF8'))))
                ORDER BY note.seq DESC LIMIT 30) n
            """);
        cmd.Parameters.AddWithValue(id);
        cmd.Parameters.AddWithValue(before ?? long.MaxValue);
        cmd.Parameters.AddWithValue(user.FindFirstValue("sub")!);
        return Results.Ok(new { notes = DecodeNotes(id, (string)(await cmd.ExecuteScalarAsync(ct))!, encryption) });
    }

    internal static bool IsFreeDecoration(string kind) => kind is
        "tree" or "flower" or "stone" or "bench" or "tent" or "lamp" or "pond" or "cloud" or "grass" or "butterfly" or "dragonfly" or "cottage" or "cypress" or "planter" or "hammock" or "wildflowers" or
        "birchpair" or "blueberry" or "toadstools" or "fernfronds" or "cattails" or "picnictable" or "stumpseat" or "vinearbor" or "stonewell" or "trailpost" or "pebblespring" or
        "snowfir" or "ambermaple" or "riverwillow" or "mandarintree" or "bamboogrove" or
        "lavender" or "sunflowers" or "tulipbed" or "hydrangea" or "cloverpatch" or
        "lotusblossom" or "pampas" or "agave" or "pumpkinvine" or "strawberrybed" or
        "nurselog" or "rockwindow" or "stonecairn" or "icequartz" or "snowdrops" or
        "fruitstand" or "ropeswing" or "footbridge" or "fishingdock" or "postbox" or
        "nestbox" or "booknook" or "campfire" or "teatray" or "gardenmill" or
        "rainbarrel" or "beachshade" or "deckchair" or "picnicquilt" or "handcart" or
        "hillsteps" or "gardengate" or "woodsledge" or "snowhut" or "starglass";

    private static async Task<IResult> Save(Layout layout, ClaimsPrincipal user, NpgsqlDataSource data, CancellationToken ct)
    {
        if (layout.Grass is < 0 or > 3 || layout.Terrain is < 0 or > 2 || layout.Sky is < 0 or > 5 || layout.Items == null || layout.Items.Any(i =>
            i == null || string.IsNullOrWhiteSpace(i.Kind) || i.Kind.Length > 64 ||
            !float.IsFinite(i.X) || !float.IsFinite(i.Y) || !float.IsFinite(i.Z) ||
            i.Yaw is < 0 or >= 360 || i.Yaw % 45 != 0 ||
            i.Id == Guid.Empty || Math.Abs(i.X*i.X+i.Y*i.Y+i.Z*i.Z-1) > .015f) ||
            layout.Items.Where(i => i.Id.HasValue).GroupBy(i => i.Id).Any(g => g.Count() > 1)) return Results.BadRequest();
        var owner = user.FindFirstValue("sub")!;
        await using var conn = await data.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await using var read = new NpgsqlCommand("SELECT revision,items,sky,terrain,grass FROM mote.planets WHERE owner=$1 FOR UPDATE", conn, tx);
        read.Parameters.AddWithValue(owner);
        Item[] previous;
        int sky, terrain, grass;
        await using (var row = await read.ExecuteReaderAsync(ct))
        {
            if (!await row.ReadAsync(ct)) return Results.NotFound();
            if (row.GetInt32(0) != layout.Revision) return Results.Conflict();
            previous = JsonSerializer.Deserialize<Item[]>(row.GetString(1))!;
            sky = layout.Sky ?? row.GetInt32(2);
            terrain = layout.Terrain ?? row.GetInt32(3);
            grass = layout.Grass ?? row.GetInt32(4);
        }
        if (layout.Items.Length > MaxItems && layout.Items.Length >= previous.Length)
            return Results.UnprocessableEntity(new { code = "decoration_limit" });
        string[] paid = layout.Items.Select(i => i.Kind).Where(kind => !IsFreeDecoration(kind)).Distinct().ToArray();
        if (paid.Length > 0)
        {
            await using var grants = new NpgsqlCommand("SELECT count(DISTINCT kind) FROM mote.shop_decoration_grants WHERE player_id=$1 AND kind=ANY($2)", conn, tx);
            grants.Parameters.AddWithValue(owner);
            grants.Parameters.AddWithValue(paid);
            if ((long)(await grants.ExecuteScalarAsync(ct))! != paid.Length) return Results.Forbid();
        }
        var assigned = layout.Items.Where(i => i.Id.HasValue).Select(i => i.Id!.Value).ToHashSet();
        var byId = previous.Where(i => i.Id.HasValue).GroupBy(i => i.Id!.Value).ToDictionary(g => g.Key, g => g.First());
        var byPosition = byId.Values.Where(i => !assigned.Contains(i.Id!.Value))
            .ToLookup(i => (i.Kind,i.X,i.Y,i.Z)).ToDictionary(g => g.Key, g => new Queue<Item>(g));
        var items = layout.Items.Select(item =>
        {
            Guid id = item.Id ?? (byPosition.TryGetValue((item.Kind,item.X,item.Y,item.Z), out var matching) && matching.TryDequeue(out var old)
                ? old.Id!.Value : Guid.NewGuid());
            string? gift = byId.TryGetValue(id, out var original) && original.Kind == item.Kind ? original.GiftFrom : null;
            return item with { Id = id, GiftFrom = gift };
        }).ToArray();

        await using var cmd = new NpgsqlCommand("UPDATE mote.planets SET revision=revision+1,items=$1,sky=$2,terrain=$3,grass=$4 WHERE owner=$5", conn, tx);
        cmd.Parameters.AddWithValue(NpgsqlDbType.Jsonb, JsonSerializer.Serialize(items));
        cmd.Parameters.AddWithValue(sky);
        cmd.Parameters.AddWithValue(terrain);
        cmd.Parameters.AddWithValue(grass);
        cmd.Parameters.AddWithValue(owner);
        await cmd.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new { owner, revision = layout.Revision+1, items, sky, terrain, grass });
    }

    private static async Task<IResult> LeaveGift(string id, Gift gift, HttpContext context, IHttpClientFactory clients, NpgsqlDataSource data, CancellationToken ct)
    {
        var visitor = context.User.FindFirstValue("sub")!;
        if (!Social.ValidPeer(id, visitor) || gift.Slot < 0) return Results.BadRequest();
        if (await Social.IsLegacyBlocked(context, clients, id, ct)) return Results.Forbid();
        await using var conn = await data.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await using var gate = new NpgsqlCommand("SELECT mote.lock_active_players(ARRAY[$1,$2])", conn, tx);
        gate.Parameters.AddWithValue(visitor);
        gate.Parameters.AddWithValue(id);
        if (await gate.ExecuteScalarAsync(ct) is not true) return Results.NotFound();
        await using var blocked = new NpgsqlCommand("SELECT mote.is_blocked($1,$2)", conn, tx);
        blocked.Parameters.AddWithValue(visitor);
        blocked.Parameters.AddWithValue(id);
        if (await blocked.ExecuteScalarAsync(ct) is true) return Results.Forbid();
        await using var cmd = new NpgsqlCommand("""
            UPDATE mote.planets SET items=jsonb_set(items, ARRAY[($1::int)::text,'GiftFrom'], to_jsonb($2::text)), revision=revision+1
            WHERE owner=$3 AND revision=$4 AND items->$1->>'Kind' IN ('pond','cloud','pebblespring') AND items->$1->>'GiftFrom' IS NULL
            """, conn, tx);
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = gift.Slot });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = visitor });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = id });
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = gift.Revision });
        if (await cmd.ExecuteNonQueryAsync(ct) != 1) return Results.Conflict();
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> DeleteNote(long seq, ClaimsPrincipal user, NpgsqlDataSource data, CancellationToken ct)
    {
        if (seq <= 0) return Results.BadRequest();
        await using var cmd = data.CreateCommand("DELETE FROM mote.notes WHERE owner=$1 AND seq=$2");
        cmd.Parameters.AddWithValue(user.FindFirstValue("sub")!);
        cmd.Parameters.AddWithValue(seq);
        await cmd.ExecuteNonQueryAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> Write(string id, Note note, HttpContext context, IHttpClientFactory clients,
        NpgsqlDataSource data, SocialEncryption encryption, DevicePush push, CancellationToken ct)
    {
        if (!Guid.TryParse(note.Id, out var key) || string.IsNullOrWhiteSpace(note.Text) || note.Text.Trim().Length > 80)
            return Results.BadRequest();
        var author = context.User.FindFirstValue("sub")!;
        if (id != author)
        {
            if (!Social.ValidPeer(id, author)) return Results.BadRequest();
            if (await Social.IsLegacyBlocked(context, clients, id, ct)) return Results.Forbid();
        }
        Guid? place = null;
        if (!string.IsNullOrEmpty(note.PlaceId))
        {
            if (!Guid.TryParse(note.PlaceId, out var placeId) || id == author) return Results.BadRequest();
            place = placeId;
        }
        await using var cmd = data.CreateCommand("""
            WITH anchor AS (SELECT item - 'GiftFrom' - 'Yaw' AS place FROM mote.planets p,
                LATERAL jsonb_array_elements(p.items) item WHERE p.owner=$1 AND item->>'Id'=$5),
            inserted AS (INSERT INTO mote.notes(owner, author, id, protected_body, place)
                SELECT $1,$2,$3,$4,(SELECT place FROM anchor) WHERE $5 IS NULL OR EXISTS (SELECT 1 FROM anchor)
            ON CONFLICT (owner, author, id) DO NOTHING RETURNING seq,owner,author),
            new_event AS (SELECT owner AS recipient,'note/' || seq::text AS event,'note' AS kind, author AS sender
                FROM inserted WHERE owner<>author), queued AS (
            """ + DevicePush.QueueNewEvent + """
             RETURNING 1)
            SELECT $5 IS NULL OR EXISTS(SELECT 1 FROM anchor) OR EXISTS(SELECT 1 FROM mote.notes WHERE owner=$1 AND author=$2 AND id=$3),
                   EXISTS(SELECT 1 FROM queued)
            """);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = id });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = author });
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = key });
        cmd.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = encryption.Seal("notes", author, id, key, note.Text.Trim()) });
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)place?.ToString() ?? DBNull.Value });
        try
        {
            await using var result = await cmd.ExecuteReaderAsync(ct);
            await result.ReadAsync(ct);
            bool valid = result.GetBoolean(0), queued = result.GetBoolean(1);
            await result.CloseAsync();
            if (queued) push.Wake();
            if (!valid) return Results.Conflict();
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Results.NotFound(); }
        return Results.NoContent();
    }
}
