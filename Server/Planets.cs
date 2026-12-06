using System.Security.Claims;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

internal static class Planets
{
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
                UPDATE mote.planets p SET items=(
                    SELECT jsonb_agg(CASE WHEN item->>'Id' IS NULL THEN item || jsonb_build_object('Id',gen_random_uuid()) ELSE item END ORDER BY ord)
                    FROM jsonb_array_elements(p.items) WITH ORDINALITY AS a(item,ord)
                ) WHERE EXISTS (SELECT 1 FROM jsonb_array_elements(p.items) item WHERE item->>'Id' IS NULL);
                """, db, transaction);
            await schema.ExecuteNonQueryAsync();
            await transaction.CommitAsync();
        }
        var routes = app.MapGroup("/api/planets").RequireAuthorization();
        routes.MapGet("/{id}", Read);
        routes.MapPut("/me/layout", Save);
        routes.MapPost("/{id}/notes", Write);
        routes.MapDelete("/me/notes/{seq:long}", DeleteNote);
        routes.MapPost("/{id}/gifts", LeaveGift);
    }

    private static async Task<IResult> Read(string id, ClaimsPrincipal user, NpgsqlDataSource data, SocialEncryption encryption, CancellationToken ct)
    {
        await using var db = await data.OpenConnectionAsync(ct);
        if (id == user.FindFirstValue("sub"))
        {
            await using var ensure = new NpgsqlCommand("INSERT INTO mote.planets(owner) VALUES ($1) ON CONFLICT DO NOTHING", db);
            ensure.Parameters.Add(new NpgsqlParameter<string> { TypedValue = id });
            await ensure.ExecuteNonQueryAsync(ct);
        }
        else
        {
            await using var ensure = new NpgsqlCommand("""
                INSERT INTO mote.planets(owner)
                SELECT player_id FROM mote.profiles WHERE player_id=$1 ON CONFLICT DO NOTHING
                """, db);
            ensure.Parameters.AddWithValue(id);
            await ensure.ExecuteNonQueryAsync(ct);
        }
        await using var cmd = new NpgsqlCommand("""
            SELECT revision, items, (
                SELECT COALESCE(jsonb_agg(to_jsonb(n) ORDER BY n.seq DESC), '[]'::jsonb)
                FROM (SELECT note.seq, note.id, note.author, profile.handle, note.place, encode(note.protected_body,'base64') AS cipher
                      FROM mote.notes note LEFT JOIN mote.profiles profile ON profile.player_id=note.author
                      WHERE note.owner=$1 ORDER BY note.seq DESC LIMIT 30) n
            ) AS notes, sky, terrain, grass FROM mote.planets WHERE owner=$1
            """, db);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = id });
        await using var row = await cmd.ExecuteReaderAsync(ct);
        if (!await row.ReadAsync(ct)) return Results.NotFound();
        return Results.Ok(new { owner = id, revision = row.GetInt32(0), sky = row.GetInt32(3), terrain = row.GetInt32(4), grass = row.GetInt32(5),
            items = JsonSerializer.Deserialize<Item[]>(row.GetString(1)),
            notes = JsonSerializer.Deserialize<JsonElement>(row.GetString(2)).EnumerateArray().Select(note => new {
                seq = note.GetProperty("seq").GetInt64(), id = note.GetProperty("id").GetGuid(), author = note.GetProperty("author").GetString(),
                authorHandle = note.GetProperty("handle").GetString(),
                place = note.GetProperty("place").Deserialize<Item>(),
                text = encryption.Open("notes", note.GetProperty("author").GetString()!, id, note.GetProperty("id").GetGuid(), Convert.FromBase64String(note.GetProperty("cipher").GetString()!)) }).ToArray() });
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
            i == null || string.IsNullOrWhiteSpace(i.Kind) ||
            i.Yaw is < 0 or >= 360 || i.Yaw % 45 != 0 ||
            i.Id == Guid.Empty || Math.Abs(i.X*i.X+i.Y*i.Y+i.Z*i.Z-1) > .015f) ||
            layout.Items.Where(i => i.Id.HasValue).GroupBy(i => i.Id).Any(g => g.Count() > 1)) return Results.BadRequest();
        // A gift belongs to the original host-approved site. Only the gift endpoint can create one.
        await using var cmd = data.CreateCommand("""
            UPDATE mote.planets p SET revision=revision+1, sky=COALESCE($4, p.sky), terrain=COALESCE($5, p.terrain), grass=COALESCE($7, p.grass), items=(
                SELECT coalesce(jsonb_agg((incoming.item - 'GiftFrom') || jsonb_build_object('Id',
                    COALESCE(incoming.item->>'Id', (SELECT old->>'Id' FROM jsonb_array_elements(p.items) old
                        WHERE old - 'GiftFrom' - 'Yaw' - 'Id'=incoming.item - 'GiftFrom' - 'Yaw' - 'Id' LIMIT 1), gen_random_uuid()::text)) || coalesce((
                    SELECT jsonb_build_object('GiftFrom', old->'GiftFrom') FROM jsonb_array_elements(p.items) old
                    WHERE old->>'GiftFrom' IS NOT NULL AND old - 'GiftFrom' - 'Yaw' - 'Id'=incoming.item - 'GiftFrom' - 'Yaw' - 'Id' LIMIT 1
                ), '{}'::jsonb) ORDER BY incoming.pos), '[]'::jsonb)
                FROM jsonb_array_elements($1) WITH ORDINALITY incoming(item,pos)
            ) WHERE owner=$2 AND revision=$3 AND NOT EXISTS (
                SELECT 1 FROM unnest($6::text[]) AS required(kind)
                WHERE NOT EXISTS (SELECT 1 FROM mote.shop_decoration_grants g
                    WHERE g.player_id=$2 AND g.kind=required.kind)
            )
            """);
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = JsonSerializer.Serialize(layout.Items) });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = user.FindFirstValue("sub")! });
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = layout.Revision });
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Integer, Value = (object?)layout.Sky ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Integer, Value = (object?)layout.Terrain ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter<string[]> { TypedValue = layout.Items.Select(i => i.Kind)
            .Where(kind => !IsFreeDecoration(kind)).Distinct(StringComparer.Ordinal).ToArray() });
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Integer, Value = (object?)layout.Grass ?? DBNull.Value });
        return await cmd.ExecuteNonQueryAsync(ct) == 1 ? Results.NoContent() : Results.Conflict();
    }

    private static async Task<IResult> LeaveGift(string id, Gift gift, ClaimsPrincipal user, NpgsqlDataSource data, CancellationToken ct)
    {
        var visitor = user.FindFirstValue("sub")!;
        if (id == visitor || gift.Slot < 0) return Results.BadRequest();
        await using var cmd = data.CreateCommand("""
            UPDATE mote.planets SET items=jsonb_set(items, ARRAY[($1::int)::text,'GiftFrom'], to_jsonb($2::text)), revision=revision+1
            WHERE owner=$3 AND revision=$4 AND items->$1->>'Kind' IN ('pond','cloud','pebblespring') AND items->$1->>'GiftFrom' IS NULL
            """);
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = gift.Slot });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = visitor });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = id });
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = gift.Revision });
        return await cmd.ExecuteNonQueryAsync(ct) == 1 ? Results.NoContent() : Results.Conflict();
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

    private static async Task<IResult> Write(string id, Note note, ClaimsPrincipal user, NpgsqlDataSource data, SocialEncryption encryption, DevicePush push, CancellationToken ct)
    {
        if (!Guid.TryParse(note.Id, out var key) || string.IsNullOrWhiteSpace(note.Text) || note.Text.Trim().Length > 80)
            return Results.BadRequest();
        Guid? place = null;
        if (!string.IsNullOrEmpty(note.PlaceId))
        {
            if (!Guid.TryParse(note.PlaceId, out var placeId) || id == user.FindFirstValue("sub")) return Results.BadRequest();
            place = placeId;
        }
        await using var cmd = data.CreateCommand("""
            WITH anchor AS (SELECT item - 'GiftFrom' - 'Yaw' AS place FROM mote.planets p,
                LATERAL jsonb_array_elements(p.items) item WHERE p.owner=$1 AND item->>'Id'=$5),
            inserted AS (INSERT INTO mote.notes(owner, author, id, protected_body, place)
                SELECT $1,$2,$3,$4,(SELECT place FROM anchor) WHERE $5 IS NULL OR EXISTS (SELECT 1 FROM anchor)
            ON CONFLICT (owner, author, id) DO NOTHING RETURNING seq,owner,author),
            new_event AS (SELECT owner AS recipient,'note/' || seq::text AS event,'note' AS kind
                FROM inserted WHERE owner<>author), queued AS (
            """ + DevicePush.QueueNewEvent + """
             RETURNING 1)
            SELECT $5 IS NULL OR EXISTS(SELECT 1 FROM anchor) OR EXISTS(SELECT 1 FROM mote.notes WHERE owner=$1 AND author=$2 AND id=$3),
                   EXISTS(SELECT 1 FROM queued)
            """);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = id });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = user.FindFirstValue("sub")! });
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = key });
        cmd.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = encryption.Seal("notes", user.FindFirstValue("sub")!, id, key, note.Text.Trim()) });
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)place?.ToString() ?? DBNull.Value });
        try
        {
            await using var result = await cmd.ExecuteReaderAsync(ct);
            await result.ReadAsync(ct);
            if (result.GetBoolean(1)) push.Wake();
            if (!result.GetBoolean(0)) return Results.Conflict();
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Results.NotFound(); }
        return Results.NoContent();
    }
}
