namespace WhaleDeck.Infrastructure.Persistence.Migrations;

internal static class WebsiteDraftTlsSql
{
    internal const string Create = """
        CREATE FUNCTION whaledeck_website_draft_tls_binding() RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE
            site uuid;
            draft website_drafts%ROWTYPE;
            snapshot jsonb;
            tls_listeners jsonb;
            expected jsonb;
        BEGIN
            PERFORM pg_advisory_xact_lock(41307401);
            IF TG_TABLE_NAME = 'website_drafts' THEN site := NEW.id;
            ELSIF TG_OP = 'DELETE' THEN site := OLD.site_id;
            ELSE site := NEW.site_id;
            END IF;
            SELECT * INTO STRICT draft FROM website_drafts WHERE id = site;
            SELECT snapshot_json::jsonb INTO snapshot FROM website_draft_revisions
                WHERE site_id = site AND site_version = draft.version;
            SELECT COALESCE(jsonb_agg(jsonb_build_object('address', address, 'port', port)
                ORDER BY address COLLATE "C", port), '[]'::jsonb) INTO tls_listeners
                FROM website_draft_listeners WHERE site_id = site AND uses_tls;
            IF draft.certificate_id IS NULL THEN
                IF tls_listeners <> '[]'::jsonb OR snapshot IS NULL OR snapshot ? 'tls' THEN
                    RAISE EXCEPTION 'website_draft_tls_snapshot_required' USING ERRCODE = '23514';
                END IF;
            ELSE
                expected := jsonb_build_object('certificateId', draft.certificate_id,
                    'certificateVersion', draft.certificate_version, 'publicSha256', draft.certificate_public_sha256,
                    'listeners', tls_listeners);
                IF tls_listeners = '[]'::jsonb OR snapshot IS NULL OR snapshot->'tls' IS DISTINCT FROM expected THEN
                    RAISE EXCEPTION 'website_draft_tls_snapshot_required' USING ERRCODE = '23514';
                END IF;
            END IF;
            RETURN NULL;
        END $$;
        CREATE CONSTRAINT TRIGGER whaledeck_website_draft_tls_record_guard AFTER INSERT OR UPDATE ON website_drafts
            DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION whaledeck_website_draft_tls_binding();
        CREATE CONSTRAINT TRIGGER whaledeck_website_draft_tls_listener_guard AFTER INSERT OR UPDATE OR DELETE ON website_draft_listeners
            DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION whaledeck_website_draft_tls_binding();
        CREATE CONSTRAINT TRIGGER whaledeck_website_draft_tls_revision_guard AFTER INSERT ON website_draft_revisions
            DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION whaledeck_website_draft_tls_binding();
        """;

    internal const string GuardDown = """
        DO $$ BEGIN
            IF EXISTS (SELECT 1 FROM website_drafts WHERE certificate_id IS NOT NULL) OR
               EXISTS (SELECT 1 FROM website_draft_listeners WHERE uses_tls) OR
               EXISTS (SELECT 1 FROM website_draft_revisions WHERE snapshot_json::jsonb ? 'tls') THEN
                RAISE EXCEPTION 'website_draft_tls_downgrade_requires_empty_history';
            END IF;
        END $$;
        """;

    internal const string Drop = """
        DROP TRIGGER whaledeck_website_draft_tls_revision_guard ON website_draft_revisions;
        DROP TRIGGER whaledeck_website_draft_tls_listener_guard ON website_draft_listeners;
        DROP TRIGGER whaledeck_website_draft_tls_record_guard ON website_drafts;
        DROP FUNCTION whaledeck_website_draft_tls_binding();
        """;
}
