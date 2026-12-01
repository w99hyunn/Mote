using System.Security.Claims;
using Npgsql;

internal static class PlanetFavorites
{
    internal sealed record Entry(string PlayerId, string Handle);

    internal static async Task MapPlanetFavoritesAsync(this WebApplication app)
    {
        var db = app.Services.GetRequiredService<NpgsqlDataSource>();
        await using var setup = db.CreateCommand("""
            CREATE TABLE IF NOT EXISTS mote.planet_favorites (
                owner text NOT NULL REFERENCES mote.profiles(player_id) ON DELETE CASCADE,
                target text NOT NULL REFERENCES mote.profiles(player_id) ON DELETE CASCADE,
                seq bigint GENERATED ALWAYS AS IDENTITY,
                PRIMARY KEY (owner, target),
                CHECK (owner <> target)
            );
            CREATE INDEX IF NOT EXISTS planet_favorites_target ON mote.planet_favorites(target);
            """);
        await setup.ExecuteNonQueryAsync();
        var routes = app.MapGroup("/api/planets/me/favorites").RequireAuthorization();
        routes.MapGet("", async (ClaimsPrincipal user, CancellationToken ct) =>
            Results.Ok(new { planets = await Read(db, user.FindFirstValue("sub")!, ct) }));
        routes.MapPut("/{target}", async (string target, ClaimsPrincipal user, CancellationToken ct) =>
        {
            string owner = user.FindFirstValue("sub")!;
            if (owner == target) return Results.BadRequest();
            await using var cmd = db.CreateCommand("""
                INSERT INTO mote.planet_favorites(owner,target) VALUES ($1,$2)
                ON CONFLICT (owner,target) DO NOTHING
                """);
            cmd.Parameters.AddWithValue(owner);
            cmd.Parameters.AddWithValue(target);
            try { await cmd.ExecuteNonQueryAsync(ct); }
            catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.ForeignKeyViolation)
            { return Results.NotFound(); }
            return Results.NoContent();
        });
        routes.MapDelete("/{target}", async (string target, ClaimsPrincipal user, CancellationToken ct) =>
        {
            await using var cmd = db.CreateCommand("DELETE FROM mote.planet_favorites WHERE owner=$1 AND target=$2");
            cmd.Parameters.AddWithValue(user.FindFirstValue("sub")!);
            cmd.Parameters.AddWithValue(target);
            await cmd.ExecuteNonQueryAsync(ct);
            return Results.NoContent();
        });
    }

    private static async Task<List<Entry>> Read(NpgsqlDataSource db, string owner, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("""
            SELECT p.player_id,p.handle FROM mote.planet_favorites f
            JOIN mote.profiles p ON p.player_id=f.target WHERE f.owner=$1 ORDER BY f.seq DESC
            """);
        cmd.Parameters.AddWithValue(owner);
        await using var rows = await cmd.ExecuteReaderAsync(ct);
        var entries = new List<Entry>();
        while (await rows.ReadAsync(ct)) entries.Add(new(rows.GetString(0), rows.GetString(1)));
        return entries;
    }
}
