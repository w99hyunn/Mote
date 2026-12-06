using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using Npgsql;

internal static class AccountDeletion
{
    private sealed record Relation(string Id);
    private const string Route = "/api/planets/me/account";

    internal static async Task MapAccountDeletion(this WebApplication app, Guid project)
    {
        var db = app.Services.GetRequiredService<NpgsqlDataSource>();
        await using var setup = db.CreateCommand("""
            CREATE TABLE IF NOT EXISTS mote.withdrawals (subject bytea PRIMARY KEY, completed boolean NOT NULL DEFAULT false);
            CREATE OR REPLACE FUNCTION mote.is_blocked(first_player text, second_player text) RETURNS boolean LANGUAGE sql STABLE AS $$
                SELECT EXISTS (SELECT 1 FROM mote.blocks WHERE (owner=first_player AND target=second_player)
                    OR (owner=second_player AND target=first_player))
            $$;
            CREATE OR REPLACE FUNCTION mote.lock_active_players(players text[]) RETURNS boolean LANGUAGE plpgsql AS $$
            DECLARE player text;
            BEGIN
                FOR player IN SELECT DISTINCT id FROM unnest(players) AS p(id)
                    WHERE id IS NOT NULL ORDER BY id LOOP
                    PERFORM pg_advisory_xact_lock(hashtextextended(player, 935741));
                    IF EXISTS (SELECT 1 FROM mote.withdrawals WHERE subject=sha256(convert_to(player,'UTF8'))) THEN
                        RETURN false;
                    END IF;
                END LOOP;
                RETURN true;
            END $$;
            CREATE OR REPLACE FUNCTION mote.check_active_players() RETURNS trigger LANGUAGE plpgsql AS $$
            DECLARE players text[];
            BEGIN
                SELECT array_agg(to_jsonb(NEW)->>field) INTO players FROM unnest(TG_ARGV) AS args(field);
                IF NOT mote.lock_active_players(players) THEN
                    RAISE EXCEPTION 'Account is closed' USING ERRCODE='23514', CONSTRAINT='mote_active_players';
                END IF;
                IF cardinality(players)=2 AND mote.is_blocked(players[1],players[2]) THEN
                    RAISE EXCEPTION 'Interaction is blocked' USING ERRCODE='23514', CONSTRAINT='mote_blocked_players';
                END IF;
                RETURN NEW;
            END $$;
            CREATE OR REPLACE TRIGGER active_profile BEFORE INSERT ON mote.profiles
                FOR EACH ROW EXECUTE FUNCTION mote.check_active_players('player_id');
            CREATE OR REPLACE TRIGGER active_planet BEFORE INSERT ON mote.planets
                FOR EACH ROW EXECUTE FUNCTION mote.check_active_players('owner');
            CREATE OR REPLACE TRIGGER active_note BEFORE INSERT ON mote.notes
                FOR EACH ROW EXECUTE FUNCTION mote.check_active_players('author','owner');
            CREATE OR REPLACE TRIGGER active_message BEFORE INSERT ON mote.messages
                FOR EACH ROW EXECUTE FUNCTION mote.check_active_players('sender','recipient');
            CREATE OR REPLACE TRIGGER active_device BEFORE INSERT ON mote.push_devices
                FOR EACH ROW EXECUTE FUNCTION mote.check_active_players('player');
            """);
        await setup.ExecuteNonQueryAsync();
        var factory = app.Services.GetRequiredService<IHttpClientFactory>();
        app.Use(async (ctx, next) =>
        {
            string? id = ctx.User.FindFirstValue("sub");
            if (id == null || ctx.GetEndpoint()?.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.IAuthorizeData>() == null)
            { await next(); return; }
            await using var check = db.CreateCommand("SELECT completed FROM mote.withdrawals WHERE subject=sha256(convert_to($1,'UTF8'))");
            check.Parameters.AddWithValue(id);
            if (await check.ExecuteScalarAsync(ctx.RequestAborted) is not bool completed)
            {
                try { await next(); }
                catch (PostgresException e) when (e.ConstraintName == "mote_active_players" && !ctx.Response.HasStarted)
                { ctx.Response.StatusCode = 410; }
                catch (PostgresException e) when (e.ConstraintName == "mote_blocked_players" && !ctx.Response.HasStarted)
                { ctx.Response.StatusCode = 403; }
                return;
            }
            bool withdrawing = HttpMethods.IsDelete(ctx.Request.Method) && string.Equals(ctx.Request.Path.Value?.TrimEnd('/'), Route, StringComparison.OrdinalIgnoreCase);
            bool login = HttpMethods.IsPost(ctx.Request.Method) && string.Equals(ctx.Request.Path.Value?.TrimEnd('/'), "/api/auth/login", StringComparison.OrdinalIgnoreCase);
            if ((withdrawing || login) && !completed && !await FinishWithdrawal(ctx, id, project, db, factory))
                ctx.Response.StatusCode = 503;
            else ctx.Response.StatusCode = withdrawing ? 204 : 410;
        });
        app.MapDelete(Route, async (HttpContext ctx) =>
        {
            string id = ctx.User.FindFirstValue("sub")!;
            await EraseData(db, id, ctx.RequestAborted);
            return await FinishWithdrawal(ctx, id, project, db, factory) ? Results.NoContent() : Results.StatusCode(503);
        }).RequireAuthorization();
    }

    private static async Task<bool> FinishWithdrawal(HttpContext ctx, string id, Guid project, NpgsqlDataSource db, IHttpClientFactory factory)
    {
        try
        {
            using var friends = factory.CreateClient("Friends");
            friends.DefaultRequestHeaders.Authorization = AuthenticationHeaderValue.Parse(ctx.Request.Headers.Authorization.ToString());
            while (true)
            {
                var page = await friends.GetFromJsonAsync<Relation[]>("v1/relationships?limit=25&offset=0&withPresence=false&withProfile=false", ctx.RequestAborted);
                if (page == null) return false;
                if (page.Length == 0) break;
                foreach (var relation in page)
                {
                    using var removed = await friends.DeleteAsync("v1/relationships/" + Uri.EscapeDataString(relation.Id), ctx.RequestAborted);
                    if (!removed.IsSuccessStatusCode && removed.StatusCode != HttpStatusCode.NotFound) return false;
                }
            }
            return await DeleteIdentity(ctx, id, project, db, factory);
        }
        catch (HttpRequestException) { return false; }
        catch (OperationCanceledException) when (!ctx.RequestAborted.IsCancellationRequested) { return false; }
    }

    private static async Task EraseData(NpgsqlDataSource db, string id, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        foreach (var sql in new[] {
            "SELECT pg_advisory_xact_lock(hashtextextended($1,935741))",
            "INSERT INTO mote.withdrawals(subject) VALUES (sha256(convert_to($1,'UTF8'))) ON CONFLICT DO NOTHING",
            "DELETE FROM mote.push_devices WHERE player=$1",
            "DELETE FROM mote.push_queue WHERE player=$1 OR sender=$1 OR (kind='message' AND event IN (SELECT seq::text FROM mote.messages WHERE sender=$1)) OR (kind='note' AND event IN (SELECT 'note/' || seq FROM mote.notes WHERE author=$1))",
            "DELETE FROM mote.messages WHERE sender=$1 OR recipient=$1",
            "DELETE FROM mote.notes WHERE author=$1",
            "DELETE FROM mote.planets WHERE owner=$1",
            """
            UPDATE mote.planets SET revision=revision+1, items=(SELECT jsonb_agg(CASE WHEN it->>'GiftFrom'=$1 THEN it-'GiftFrom' ELSE it END ORDER BY n)
            FROM jsonb_array_elements(items) WITH ORDINALITY AS entries(it,n))
            WHERE items @> jsonb_build_array(jsonb_build_object('GiftFrom',$1::text))
            """,
            "DELETE FROM mote.profiles WHERE player_id=$1"
        })
        {
            await using var cmd = new NpgsqlCommand(sql,conn,tx);
            cmd.Parameters.AddWithValue(id);
            await cmd.ExecuteNonQueryAsync();
        }
        await tx.CommitAsync();
    }

    internal static async Task<int> RepairWithdrawnData(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var query = db.CreateCommand("""
            WITH players AS (
                SELECT player_id AS id FROM mote.profiles UNION SELECT owner FROM mote.planets
                UNION SELECT player FROM mote.push_devices UNION SELECT author FROM mote.notes
                UNION SELECT sender FROM mote.messages UNION SELECT recipient FROM mote.messages
                UNION SELECT element->>'GiftFrom' FROM mote.planets,LATERAL jsonb_array_elements(items) element
                    WHERE element->>'GiftFrom' IS NOT NULL
            ) SELECT p.id FROM players p JOIN mote.withdrawals w ON w.subject=sha256(convert_to(p.id,'UTF8'))
            """);
        var ids = new List<string>();
        await using (var rows = await query.ExecuteReaderAsync(ct))
            while (await rows.ReadAsync(ct)) ids.Add(rows.GetString(0));
        foreach (string id in ids) await EraseData(db, id, ct);
        return ids.Count;
    }

    private static async Task<bool> DeleteIdentity(HttpContext ctx, string id, Guid project, NpgsqlDataSource db, IHttpClientFactory factory)
    {
        using var http = factory.CreateClient("PlayerAuth");
        using var request = new HttpRequestMessage(HttpMethod.Delete, "https://player-auth.services.api.unity.com/v1/users/" + Uri.EscapeDataString(id));
        request.Headers.Authorization = AuthenticationHeaderValue.Parse(ctx.Request.Headers.Authorization.ToString());
        request.Headers.Add("ProjectId",project.ToString());
        using var result = await http.SendAsync(request);
        if (!result.IsSuccessStatusCode && result.StatusCode != HttpStatusCode.NotFound) return false;
        await using var done = db.CreateCommand("UPDATE mote.withdrawals SET completed=true WHERE subject=sha256(convert_to($1,'UTF8'))");
        done.Parameters.AddWithValue(id);
        await done.ExecuteNonQueryAsync();
        return true;
    }
}
