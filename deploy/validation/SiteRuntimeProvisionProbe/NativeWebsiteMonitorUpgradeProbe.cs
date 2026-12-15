using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using WhaleDeck.Infrastructure.Persistence;

internal static class NativeWebsiteMonitorUpgradeProbe
{
    // The worker has already published this site in its disposable PostgreSQL database.
    // Rehearse the exact migration in a transaction, including the previous table and history.
    internal static async Task RunAsync(PlatformDbContext db, Guid siteId, string owner)
    {
        const string before = "20261215175238_WebsiteAvailability";
        const string after = "20261215221414_WebsiteMonitorDiagnostics";
        var migrator = db.GetService<IMigrator>();
        var down = migrator.GenerateScript(after, before, MigrationsSqlGenerationOptions.NoTransactions);
        var up = migrator.GenerateScript(before, after, MigrationsSqlGenerationOptions.NoTransactions);
        await using var connection = new NpgsqlConnection(db.Database.GetConnectionString());
        await connection.OpenAsync();
        foreach (var state in new[] { "Paused", "Up" })
        {
            await using var transaction = await connection.BeginTransactionAsync();
            async Task Execute(string sql)
            {
                await using var command = new NpgsqlCommand(sql, connection, transaction);
                await command.ExecuteNonQueryAsync();
            }
            await Execute(down);
            await using (var insert = new NpgsqlCommand("""
                INSERT INTO website_availability_monitors
                    (site_id, owner_subject, published_version, revision, listener_index, hostname_index,
                     state, consecutive_failures, protected_grant, due_at_utc, checked_at_utc, last_result, last_status)
                VALUES (@site, @owner, 1, 3, 0, 0, @state, 0,
                    CASE WHEN @state='Up' THEN decode(repeat('ab', 32), 'hex') END,
                    CASE WHEN @state='Up' THEN now()+interval '5 minutes' END,
                    CASE WHEN @state='Up' THEN now() END,
                    CASE WHEN @state='Up' THEN 'Response' END,
                    CASE WHEN @state='Up' THEN 200 END)
                """, connection, transaction))
            {
                insert.Parameters.AddWithValue("site", siteId);
                insert.Parameters.AddWithValue("owner", owner);
                insert.Parameters.AddWithValue("state", state);
                Require(await insert.ExecuteNonQueryAsync() == 1);
            }
            await Execute("CREATE TEMP TABLE old_sample ON COMMIT DROP AS SELECT to_jsonb(m) AS sample FROM website_availability_monitors m");
            await Execute(up);
            await using (var compare = new NpgsqlCommand("""
                SELECT count(*) = 1 FROM website_availability_monitors m CROSS JOIN old_sample o
                WHERE m.site_id = @site AND m.issue_code IS NULL AND m.paused_at_utc IS NULL
                  AND (to_jsonb(m) - 'issue_code' - 'paused_at_utc') = o.sample
                """, connection, transaction))
            {
                compare.Parameters.AddWithValue("site", siteId);
                Require(await compare.ExecuteScalarAsync() is true);
            }

            async Task Reject(string sql)
            {
                await transaction.SaveAsync("bad_sample");
                try { await Execute(sql); }
                catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.CheckViolation &&
                    error.ConstraintName == "ck_website_monitor_issue")
                {
                    await transaction.RollbackAsync("bad_sample");
                    return;
                }
                throw new InvalidOperationException("Unexpected website diagnostic accepted");
            }
            await Reject("UPDATE website_availability_monitors SET issue_code='AdministratorRequired'");
            await Reject("UPDATE website_availability_monitors SET paused_at_utc=now()");
            await Reject("UPDATE website_availability_monitors SET issue_code='IdentityUnavailable'");
            await Reject("UPDATE website_availability_monitors SET issue_code='Unknown', paused_at_utc=now()");
            if (state == "Up")
                await Reject("UPDATE website_availability_monitors SET issue_code='RuntimeChanged', paused_at_utc=now()");
            await transaction.RollbackAsync();
        }
    }

    private static void Require(bool passed)
    {
        if (!passed) throw new InvalidOperationException("Website monitor migration changed a pre-existing schedule");
    }
}
