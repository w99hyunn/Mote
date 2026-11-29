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
            CREATE TABLE IF NOT EXISTS mote.withdrawals (subject bytea PRIMARY KEY, completed boolean NOT NULL DEFAULT false)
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
            { await next(); return; }
            bool withdrawing = HttpMethods.IsDelete(ctx.Request.Method) && string.Equals(ctx.Request.Path.Value?.TrimEnd('/'), Route, StringComparison.OrdinalIgnoreCase);
            bool login = HttpMethods.IsPost(ctx.Request.Method) && string.Equals(ctx.Request.Path.Value?.TrimEnd('/'), "/api/auth/login", StringComparison.OrdinalIgnoreCase);
            if ((withdrawing || login) && !completed && !await DeleteIdentity(ctx, id, project, db, factory))
                ctx.Response.StatusCode = 503;
            else ctx.Response.StatusCode = withdrawing ? 204 : 410;
        });
        app.MapDelete(Route, async (HttpContext ctx) =>
        {
            string id = ctx.User.FindFirstValue("sub")!;
            using var friends = factory.CreateClient("Friends");
            friends.DefaultRequestHeaders.Authorization = AuthenticationHeaderValue.Parse(ctx.Request.Headers.Authorization.ToString());
            while (true)
            {
                var page = await friends.GetFromJsonAsync<Relation[]>("v1/relationships?limit=25&offset=0&withPresence=false&withProfile=false", ctx.RequestAborted);
                if (page == null) return Results.StatusCode(502);
                if (page.Length == 0) break;
                foreach (var relation in page)
                {
                    using var removed = await friends.DeleteAsync("v1/relationships/" + Uri.EscapeDataString(relation.Id), ctx.RequestAborted);
                    if (!removed.IsSuccessStatusCode && removed.StatusCode != HttpStatusCode.NotFound) return Results.StatusCode(503);
                }
            }
            await EraseData(db, id, ctx.RequestAborted);
            return await DeleteIdentity(ctx,id,project,db,factory) ? Results.NoContent() : Results.StatusCode(503);
        }).RequireAuthorization();
    }

    private static async Task EraseData(NpgsqlDataSource db, string id, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        foreach (var sql in new[] {
            "INSERT INTO mote.withdrawals(subject) VALUES (sha256(convert_to($1,'UTF8'))) ON CONFLICT DO NOTHING",
            "DELETE FROM mote.push_devices WHERE player=$1",
            "DELETE FROM mote.push_queue WHERE kind='message' AND event IN (SELECT seq::text FROM mote.messages WHERE sender=$1)",
            "DELETE FROM mote.push_queue WHERE kind='note' AND event IN (SELECT 'note/' || seq FROM mote.notes WHERE author=$1)",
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
