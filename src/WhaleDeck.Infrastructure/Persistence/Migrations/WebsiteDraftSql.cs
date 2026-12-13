namespace WhaleDeck.Infrastructure.Persistence.Migrations;

internal static class WebsiteDraftSql
{
    internal const string Create = """
        CREATE FUNCTION whaledeck_website_draft_identity() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            PERFORM pg_advisory_xact_lock(41307401);
            IF TG_OP = 'DELETE' THEN
                RAISE EXCEPTION 'website_draft_tombstone_required' USING ERRCODE = '23514';
            END IF;
            IF NOT EXISTS (SELECT 1 FROM managed_resources r WHERE r.id = NEW.id
                AND r.resource_type = 'Website' AND r.source = 'WebsiteDraft' AND r.protection_level = 'Managed'
                AND r.external_id = 'site:' || replace(NEW.id::text, '-', '')) THEN
                RAISE EXCEPTION 'website_draft_resource_binding_required' USING ERRCODE = '23514';
            END IF;
            IF TG_OP = 'UPDATE' AND
                (NEW.id IS DISTINCT FROM OLD.id OR NEW.owner_subject IS DISTINCT FROM OLD.owner_subject OR
                 NEW.content_root_id IS DISTINCT FROM OLD.content_root_id OR NEW.created_at_utc IS DISTINCT FROM OLD.created_at_utc OR
                 OLD.state <> 'Draft' OR NEW.version <> OLD.version + 1 OR NEW.catalog_revision <= OLD.catalog_revision) THEN
                RAISE EXCEPTION 'website_draft_identity_or_version_immutable' USING ERRCODE = '23514';
            END IF;
            RETURN NEW;
        END $$;
        CREATE TRIGGER whaledeck_website_draft_identity_guard BEFORE INSERT OR UPDATE OR DELETE ON website_drafts
            FOR EACH ROW EXECUTE FUNCTION whaledeck_website_draft_identity();

        CREATE FUNCTION whaledeck_website_draft_revision_immutable() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            RAISE EXCEPTION 'website_draft_revision_immutable' USING ERRCODE = '23514';
        END $$;
        CREATE TRIGGER whaledeck_website_draft_revision_immutable_guard BEFORE UPDATE OR DELETE ON website_draft_revisions
            FOR EACH ROW EXECUTE FUNCTION whaledeck_website_draft_revision_immutable();

        CREATE FUNCTION whaledeck_website_draft_revision_binding() RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE
            draft website_drafts%ROWTYPE;
            snapshot jsonb;
            listeners jsonb;
            names jsonb;
        BEGIN
            PERFORM pg_advisory_xact_lock(41307401);
            SELECT * INTO STRICT draft FROM website_drafts WHERE id = NEW.site_id;
            snapshot := NEW.snapshot_json::jsonb;
            SELECT COALESCE(jsonb_agg(jsonb_build_object('address', address, 'port', port)
                ORDER BY address COLLATE "C", port), '[]'::jsonb) INTO listeners
                FROM website_draft_listeners WHERE site_id = NEW.site_id;
            SELECT COALESCE(jsonb_agg(name ORDER BY name COLLATE "C"), '[]'::jsonb) INTO names
                FROM website_draft_hostnames WHERE site_id = NEW.site_id;
            IF NOT ((NEW.actor_subject = draft.owner_subject AND NEW.site_version = draft.version AND
                NEW.catalog_revision = draft.catalog_revision AND NEW.created_at_utc = draft.updated_at_utc AND
                (snapshot->>'siteId')::uuid = draft.id AND (snapshot->'routing'->>'id')::uuid = draft.id AND
                snapshot->>'displayName' = draft.display_name AND snapshot->>'contentRootId' = draft.content_root_id AND
                (snapshot->>'version')::bigint = draft.version AND (snapshot->>'catalogRevision')::bigint = draft.catalog_revision AND
                snapshot->>'state' = draft.state AND (snapshot->'routing'->>'isDefault')::boolean = draft.is_default AND
                (snapshot->>'createdAtUtc')::timestamptz = draft.created_at_utc AND
                (snapshot->>'updatedAtUtc')::timestamptz = draft.updated_at_utc AND
                snapshot->'routing'->'listeners' = listeners AND snapshot->'routing'->'hostnames' = names AND
                ((NEW.action = 'DeleteDraft' AND draft.state = 'DeletedDraft') OR
                 (NEW.action IN ('Create','Replace') AND draft.state = 'Draft'))) IS TRUE) THEN
                RAISE EXCEPTION 'website_draft_revision_binding_required' USING ERRCODE = '23514';
            END IF;
            RETURN NEW;
        END $$;
        CREATE CONSTRAINT TRIGGER whaledeck_website_draft_revision_binding_guard AFTER INSERT ON website_draft_revisions
            DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION whaledeck_website_draft_revision_binding();

        CREATE FUNCTION whaledeck_website_catalog_epoch() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            PERFORM pg_advisory_xact_lock(41307401);
            IF TG_OP = 'DELETE' OR NEW.id <> OLD.id OR NEW.revision <> OLD.revision + 1 THEN
                RAISE EXCEPTION 'website_catalog_epoch_monotonic' USING ERRCODE = '23514';
            END IF;
            RETURN NEW;
        END $$;
        CREATE TRIGGER whaledeck_website_catalog_epoch_guard BEFORE UPDATE OR DELETE ON website_catalog_state
            FOR EACH ROW EXECUTE FUNCTION whaledeck_website_catalog_epoch();
        """;

    internal const string GuardDown = """
        DO $$ BEGIN
            IF EXISTS (SELECT 1 FROM website_drafts) OR EXISTS (SELECT 1 FROM website_draft_revisions) THEN
                RAISE EXCEPTION 'website_draft_downgrade_requires_empty_tables';
            END IF;
        END $$;
        """;

    internal const string Drop = """
        DROP TRIGGER whaledeck_website_draft_revision_binding_guard ON website_draft_revisions;
        DROP TRIGGER whaledeck_website_draft_revision_immutable_guard ON website_draft_revisions;
        DROP TRIGGER whaledeck_website_draft_identity_guard ON website_drafts;
        DROP TRIGGER whaledeck_website_catalog_epoch_guard ON website_catalog_state;
        DROP FUNCTION whaledeck_website_draft_revision_binding();
        DROP FUNCTION whaledeck_website_draft_revision_immutable();
        DROP FUNCTION whaledeck_website_draft_identity();
        DROP FUNCTION whaledeck_website_catalog_epoch();
        """;
}
