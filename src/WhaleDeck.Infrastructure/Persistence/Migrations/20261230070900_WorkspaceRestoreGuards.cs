using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace WhaleDeck.Infrastructure.Persistence.Migrations;

[DbContext(typeof(PlatformDbContext))]
[Migration("20261230070900_WorkspaceRestoreGuards")]
public sealed class WorkspaceRestoreGuards : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE FUNCTION whaledeck_workspace_restore_admission() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            PERFORM 1 FROM development_workspaces w
                JOIN development_workspace_archives a ON a.workspace_id = w.id
                JOIN development_workspace_archive_steps s ON s.archive_id = a.id
                WHERE w.id = NEW.workspace_id AND w.state = 'StorageAllocated' AND w.lifecycle_state = 'Stopped'
                    AND w.lifecycle_version = a.expected_epoch AND a.id = NEW.archive_id
                    AND a.phase = 'verify' AND a.finished_at_utc IS NOT NULL AND a.verify_json IS NOT NULL
                    AND s.id = NEW.verification_id AND s.phase = 'verify' AND s.settled_at_utc IS NOT NULL
                FOR UPDATE OF w;
            IF NOT FOUND OR NEW.phase <> 'Submit' THEN
                RAISE EXCEPTION 'workspace_restore_invalid_archive'
                    USING ERRCODE = '23514', CONSTRAINT = 'ck_workspace_restore_admission';
            END IF;
            RETURN NEW;
        END $$;
        CREATE TRIGGER workspace_restore_admission BEFORE INSERT ON development_workspace_restores
            FOR EACH ROW EXECUTE FUNCTION whaledeck_workspace_restore_admission();

        CREATE FUNCTION whaledeck_workspace_restore_fence() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            IF EXISTS (SELECT 1 FROM development_workspace_restores WHERE workspace_id = OLD.id AND finished_at_utc IS NULL) THEN
                RAISE EXCEPTION 'workspace_restore_not_settled'
                    USING ERRCODE = '23514', CONSTRAINT = 'ck_workspace_restore_not_settled';
            END IF;
            IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
            RETURN NEW;
        END $$;
        CREATE TRIGGER workspace_restore_fence BEFORE UPDATE OR DELETE ON development_workspaces
            FOR EACH ROW EXECUTE FUNCTION whaledeck_workspace_restore_fence();
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        LOCK TABLE development_workspace_restores IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN
            IF EXISTS (SELECT 1 FROM development_workspace_restores) THEN
                RAISE EXCEPTION 'workspace_restore_history_present';
            END IF;
        END $$;
        DROP TRIGGER workspace_restore_fence ON development_workspaces;
        DROP FUNCTION whaledeck_workspace_restore_fence();
        DROP TRIGGER workspace_restore_admission ON development_workspace_restores;
        DROP FUNCTION whaledeck_workspace_restore_admission();
        """);
}
