using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npgsql;

internal sealed class SocialEncryption
{
    private readonly Dictionary<byte, byte[]> keys;
    private readonly byte active;

    public SocialEncryption(IConfiguration config)
    {
        keys = config.GetSection("SocialEncryption:Keys").GetChildren().ToDictionary(
            section => byte.Parse(section.Key), section => Convert.FromBase64String(section.Value!));
        if (!byte.TryParse(config["SocialEncryption:ActiveKey"], out active) ||
            !keys.ContainsKey(active) || keys.Values.Any(key => key.Length != 32))
            throw new InvalidOperationException("Configure SocialEncryption active key and 32-byte key ring.");
    }

    private static byte[] Context(string kind, string author, string target, Guid id) =>
        JsonSerializer.SerializeToUtf8Bytes(new[] { "mote-social-v1", kind, author, target, id.ToString("D") });

    internal string CacheKey(string player) => Convert.ToBase64String(
        HMACSHA512.HashData(keys[active], JsonSerializer.SerializeToUtf8Bytes(new[] { "mote-local-cache-v2", player })));

    internal byte[] Seal(string kind, string author, string target, Guid id, string text)
    {
        byte[] plain = Encoding.UTF8.GetBytes(text);
        byte[] packet = new byte[29 + plain.Length];
        packet[0] = active;
        RandomNumberGenerator.Fill(packet.AsSpan(1, 12));
        using var aes = new AesGcm(keys[active], 16);
        aes.Encrypt(packet.AsSpan(1, 12), plain, packet.AsSpan(29), packet.AsSpan(13, 16), Context(kind, author, target, id));
        return packet;
    }

    internal string Open(string kind, string author, string target, Guid id, byte[] packet)
    {
        if (packet.Length < 29 || !keys.TryGetValue(packet[0], out var key))
            throw new CryptographicException("Invalid social data envelope or missing key.");
        byte[] plain = new byte[packet.Length - 29];
        using var aes = new AesGcm(key, 16);
        aes.Decrypt(packet.AsSpan(1, 12), packet.AsSpan(29), packet.AsSpan(13, 16), plain, Context(kind, author, target, id));
        return Encoding.UTF8.GetString(plain);
    }

    internal async Task Prepare(NpgsqlDataSource data, bool migrateExisting)
    {
        await using var check = data.CreateCommand("""
            SELECT
                EXISTS(SELECT 1 FROM information_schema.columns WHERE table_schema='mote' AND table_name='messages'
                    AND column_name='protected_body' AND is_nullable='NO'),
                EXISTS(SELECT 1 FROM information_schema.columns WHERE table_schema='mote' AND table_name='notes'
                    AND column_name='protected_body' AND is_nullable='NO'),
                EXISTS(SELECT 1 FROM mote.messages), EXISTS(SELECT 1 FROM mote.notes)
            """);
        bool ready, needsApproval;
        await using (var reader = await check.ExecuteReaderAsync())
        {
            await reader.ReadAsync();
            bool messagesReady = reader.GetBoolean(0), notesReady = reader.GetBoolean(1);
            ready = messagesReady && notesReady;
            needsApproval = (!messagesReady && reader.GetBoolean(2)) || (!notesReady && reader.GetBoolean(3));
        }
        if (ready) { await VerifyKeyRing(data); return; }
        if (needsApproval && !migrateExisting)
            throw new InvalidOperationException("Existing social data requires --migrate-social-storage before startup.");
        await Migrate(data);
    }

    private async Task VerifyKeyRing(NpgsqlDataSource data)
    {
        await using var db = await data.OpenConnectionAsync();
        await using var tx = await db.BeginTransactionAsync();
        await using var setup = new NpgsqlCommand("""
            SELECT pg_advisory_xact_lock(935741, 2);
            CREATE TABLE IF NOT EXISTS mote.social_key_ids (id integer PRIMARY KEY, verifier bytea NOT NULL);
            """, db, tx);
        await setup.ExecuteNonQueryAsync();
        foreach (var (id, key) in keys)
        {
            var verifier = HMACSHA256.HashData(key, "Mote database key verification v1"u8);
            await using var insert = new NpgsqlCommand("""
                INSERT INTO mote.social_key_ids VALUES ($1,$2) ON CONFLICT DO NOTHING
                """, db, tx);
            insert.Parameters.AddWithValue((int)id);
            insert.Parameters.AddWithValue(verifier);
            await insert.ExecuteNonQueryAsync();
        }
        await using var check = new NpgsqlCommand("SELECT id, verifier FROM mote.social_key_ids", db, tx);
        await using (var reader = await check.ExecuteReaderAsync())
            while (await reader.ReadAsync())
            {
                if (!keys.TryGetValue(checked((byte)reader.GetInt32(0)), out var key) ||
                    !CryptographicOperations.FixedTimeEquals(reader.GetFieldValue<byte[]>(1),
                        HMACSHA256.HashData(key, "Mote database key verification v1"u8)))
                    throw new InvalidOperationException("A previously registered social encryption key is missing or changed.");
            }
        await tx.CommitAsync();
    }

    // Both table descriptions are internal constants. Old servers must be stopped for this migration.
    internal async Task Migrate(NpgsqlDataSource data)
    {
        await VerifyKeyRing(data);
        foreach (var (table, author, target, id) in new[] {
            ("messages", "sender", "recipient", "message_id"), ("notes", "author", "owner", "id") })
        {
            await using var db = await data.OpenConnectionAsync();
            await using var tx = await db.BeginTransactionAsync();
            await using var schema = new NpgsqlCommand($"""
                SELECT pg_advisory_xact_lock(935741, 2);
                ALTER TABLE mote.{table} ADD COLUMN IF NOT EXISTS protected_body bytea;
                """, db, tx);
            await schema.ExecuteNonQueryAsync();
            long last = 0;
            while (true)
            {
                var rows = new List<(long Seq, byte[] Cipher)>();
                await using var select = new NpgsqlCommand($"""
                    SELECT seq,{author},{target},{id},body FROM mote.{table}
                    WHERE seq>$1 AND protected_body IS NULL ORDER BY seq LIMIT 256
                    """, db, tx);
                select.Parameters.AddWithValue(last);
                await using (var reader = await select.ExecuteReaderAsync())
                    while (await reader.ReadAsync())
                        rows.Add((reader.GetInt64(0), Seal(table, reader.GetString(1), reader.GetString(2),
                            reader.GetGuid(3), reader.GetString(4))));
                if (rows.Count == 0) break;
                foreach (var row in rows)
                {
                    await using var update = new NpgsqlCommand(
                        $"UPDATE mote.{table} SET protected_body=$1,body='' WHERE seq=$2", db, tx);
                    update.Parameters.AddWithValue(row.Cipher);
                    update.Parameters.AddWithValue(row.Seq);
                    await update.ExecuteNonQueryAsync();
                }
                last = rows[^1].Seq;
            }
            await using var enforce = new NpgsqlCommand($"""
                ALTER TABLE mote.{table} ALTER COLUMN protected_body SET NOT NULL;
                ALTER TABLE mote.{table} ALTER COLUMN body SET DEFAULT '';
                DO $$ BEGIN
                  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname='body_must_be_empty' AND conrelid='mote.{table}'::regclass) THEN
                    ALTER TABLE mote.{table} ADD CONSTRAINT body_must_be_empty CHECK (body='');
                  END IF;
                END $$;
                """, db, tx);
            await enforce.ExecuteNonQueryAsync();
            await tx.CommitAsync();
        }
    }
}
