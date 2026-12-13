namespace WhaleDeck.Infrastructure.Persistence.Migrations;

internal static class WebsitePublicationSql
{
    internal const string Create = """
        CREATE UNIQUE INDEX ux_website_publication_active_host ON website_publication_intents ((1)) WHERE completed_at_utc IS NULL;
        CREATE FUNCTION whaledeck_website_publication_intent_guard() RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE mutable text[] := ARRAY['state','version','lease_token','lease_expires_at_utc','root_started_at_utc','completed_at_utc','result_code','evidence_json','evidence_sha256'];
        BEGIN
            PERFORM pg_advisory_xact_lock(41307401);
            IF TG_OP = 'DELETE' THEN RAISE EXCEPTION 'website_publication_history_required' USING ERRCODE='23514'; END IF;
            IF TG_OP = 'INSERT' THEN
                IF NEW.state <> 'Queued' OR NEW.version <> 0 OR NOT EXISTS (
                    SELECT 1 FROM website_drafts d JOIN website_draft_revisions r ON r.site_id=d.id
                    WHERE d.id=NEW.site_id AND d.owner_subject=NEW.actor_subject AND d.content_root_id=NEW.content_root_id AND r.id=NEW.draft_revision_id
                    AND ((NEW.action='Publish' AND r.site_version=d.version AND d.state='Draft') OR
                      (NEW.action='Unpublish' AND EXISTS (SELECT 1 FROM website_published_sites p WHERE p.site_id=d.id AND p.is_active AND p.draft_revision_id=r.id)))) THEN
                    RAISE EXCEPTION 'website_publication_draft_binding_required' USING ERRCODE='23514';
                END IF;
            ELSIF (to_jsonb(NEW)-mutable) IS DISTINCT FROM (to_jsonb(OLD)-mutable) OR NEW.version <> OLD.version+1 OR
                NOT ((OLD.state='Queued' AND NEW.state IN ('Executing','Cancelled')) OR
                     (OLD.state='Executing' AND NEW.state IN ('Applied','Restored','Unknown')) OR
                     (OLD.state='Unknown' AND NEW.state IN ('Applied','Restored','Unknown'))) OR
                (OLD.state<>'Queued' AND (NEW.lease_token IS DISTINCT FROM OLD.lease_token OR NEW.root_started_at_utc IS DISTINCT FROM OLD.root_started_at_utc)) THEN
                RAISE EXCEPTION 'website_publication_identity_or_transition_invalid' USING ERRCODE='23514';
            END IF;
            RETURN NEW;
        END $$;
        CREATE TRIGGER whaledeck_website_publication_intent_guard BEFORE INSERT OR UPDATE OR DELETE ON website_publication_intents
            FOR EACH ROW EXECUTE FUNCTION whaledeck_website_publication_intent_guard();

        CREATE FUNCTION whaledeck_website_publication_event_guard() RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE intent website_publication_intents%ROWTYPE;
        BEGIN
            IF TG_OP <> 'INSERT' THEN RAISE EXCEPTION 'website_publication_event_immutable' USING ERRCODE='23514'; END IF;
            SELECT * INTO STRICT intent FROM website_publication_intents WHERE id=NEW.intent_id;
            IF NEW.sequence<>intent.version OR NEW.state<>intent.state OR NEW.request_sha256<>intent.request_sha256 OR
               NEW.evidence_sha256 IS DISTINCT FROM intent.evidence_sha256 THEN
                RAISE EXCEPTION 'website_publication_event_binding_required' USING ERRCODE='23514';
            END IF;
            RETURN NEW;
        END $$;
        CREATE TRIGGER whaledeck_website_publication_event_immutable BEFORE UPDATE OR DELETE ON website_publication_events
            FOR EACH ROW EXECUTE FUNCTION whaledeck_website_publication_event_guard();
        CREATE CONSTRAINT TRIGGER whaledeck_website_publication_event_binding AFTER INSERT ON website_publication_events
            DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION whaledeck_website_publication_event_guard();

        CREATE FUNCTION whaledeck_website_publication_host_guard() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            PERFORM pg_advisory_xact_lock(41307401);
            IF TG_OP='DELETE' OR NEW.id<>OLD.id OR NEW.version<>OLD.version+1 OR
                NEW.published_version NOT IN (OLD.published_version,OLD.published_version+1) OR
                (NEW.published_version=OLD.published_version AND NEW.generation<>OLD.generation) OR
                (OLD.runtime_instance_id IS NOT NULL AND (NEW.runtime_instance_id IS DISTINCT FROM OLD.runtime_instance_id OR
                    NEW.host_resource_id IS DISTINCT FROM OLD.host_resource_id OR NEW.content_root_id IS DISTINCT FROM OLD.content_root_id OR
                    NEW.topology_sha256 IS DISTINCT FROM OLD.topology_sha256)) THEN
                RAISE EXCEPTION 'website_publication_host_fence_invalid' USING ERRCODE='23514';
            END IF;
            RETURN NEW;
        END $$;
        CREATE TRIGGER whaledeck_website_publication_host_guard BEFORE UPDATE OR DELETE ON website_publication_host
            FOR EACH ROW EXECUTE FUNCTION whaledeck_website_publication_host_guard();

        CREATE FUNCTION whaledeck_website_publication_host_binding() RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE intent website_publication_intents%ROWTYPE;
        BEGIN
            IF NEW.published_version=OLD.published_version+1 THEN
                SELECT * INTO intent FROM website_publication_intents WHERE id=OLD.active_intent_id;
                IF NOT ((intent.state='Applied' AND intent.expected_host_version=OLD.published_version AND
                    intent.previous_generation=OLD.generation AND intent.target_generation=NEW.generation AND NEW.active_intent_id IS NULL
                    AND EXISTS (SELECT 1 FROM website_published_sites p WHERE p.last_intent_id=intent.id AND p.site_id=intent.site_id
                        AND p.version=intent.expected_published_version+1 AND p.host_published_version=NEW.published_version)) IS TRUE) THEN
                    RAISE EXCEPTION 'website_publication_confirmed_host_required' USING ERRCODE='23514';
                END IF;
            ELSIF OLD.active_intent_id IS NOT NULL AND NEW.active_intent_id IS NULL THEN
                IF NOT EXISTS (SELECT 1 FROM website_publication_intents WHERE id=OLD.active_intent_id AND state IN ('Restored','Cancelled')) THEN
                    RAISE EXCEPTION 'website_publication_unresolved_host_fence' USING ERRCODE='23514';
                END IF;
            END IF;
            IF NEW.active_intent_id IS NOT NULL AND NOT EXISTS (SELECT 1 FROM website_publication_intents i WHERE i.id=NEW.active_intent_id
                AND i.state IN ('Queued','Executing','Unknown') AND i.expected_host_version=NEW.published_version AND i.previous_generation=NEW.generation
                AND i.runtime_instance_id=NEW.runtime_instance_id AND i.topology_sha256=NEW.topology_sha256) THEN
                RAISE EXCEPTION 'website_publication_host_intent_binding_required' USING ERRCODE='23514';
            END IF;
            RETURN NEW;
        END $$;
        CREATE CONSTRAINT TRIGGER whaledeck_website_publication_host_binding AFTER UPDATE ON website_publication_host
            DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION whaledeck_website_publication_host_binding();

        CREATE FUNCTION whaledeck_website_publication_binding() RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE intent website_publication_intents%ROWTYPE; host website_publication_host%ROWTYPE; before_peers jsonb; target_peers jsonb;
        BEGIN
            SELECT * INTO STRICT intent FROM website_publication_intents WHERE id=NEW.id;
            SELECT * INTO STRICT host FROM website_publication_host WHERE id=1;
            SELECT COALESCE(jsonb_agg(value ORDER BY value->'draft'->>'siteId'),'[]'::jsonb) INTO before_peers
                FROM jsonb_array_elements(intent.before_json::jsonb) WHERE value->'draft'->>'siteId'<>intent.site_id::text;
            SELECT COALESCE(jsonb_agg(value ORDER BY value->'draft'->>'siteId'),'[]'::jsonb) INTO target_peers
                FROM jsonb_array_elements(intent.target_json::jsonb) WHERE value->'draft'->>'siteId'<>intent.site_id::text;
            IF before_peers IS DISTINCT FROM target_peers OR NOT EXISTS (SELECT 1 FROM operation_jobs j
                WHERE j.id=intent.id AND j.actor_subject=intent.actor_subject AND j.resource_id=intent.site_id
                  AND j.job_type='websites.'||lower(intent.action) AND j.idempotency_key=intent.idempotency_key::text)
                OR NOT EXISTS (SELECT 1 FROM website_publication_events e WHERE e.intent_id=intent.id AND e.sequence=intent.version)
                OR ((intent.state IN ('Queued','Executing','Unknown')) <> (host.active_intent_id=intent.id)) IS TRUE THEN
                RAISE EXCEPTION 'website_publication_host_job_history_binding_required' USING ERRCODE='23514';
            END IF;
            IF intent.state IN ('Queued','Executing','Unknown') AND NOT ((host.active_intent_id=intent.id AND host.published_version=intent.expected_host_version
                 AND host.generation=intent.previous_generation AND host.runtime_instance_id=intent.runtime_instance_id
                 AND host.topology_sha256=intent.topology_sha256 AND host.content_root_id=intent.content_root_id AND host.host_resource_id=intent.host_resource_id) IS TRUE) THEN
                RAISE EXCEPTION 'website_publication_active_fence_required' USING ERRCODE='23514';
            END IF;
            IF intent.action='Publish' AND NOT EXISTS (SELECT 1 FROM jsonb_array_elements(intent.target_json::jsonb) v
                JOIN website_draft_revisions r ON r.id=(v->>'draftRevisionId')::uuid
                WHERE r.id=intent.draft_revision_id AND r.site_id=intent.site_id AND v->'draft'=r.snapshot_json::jsonb) THEN
                RAISE EXCEPTION 'website_publication_target_revision_required' USING ERRCODE='23514';
            END IF;
            IF intent.action='Unpublish' AND EXISTS (SELECT 1 FROM jsonb_array_elements(intent.target_json::jsonb) v WHERE v->'draft'->>'siteId'=intent.site_id::text) THEN
                RAISE EXCEPTION 'website_publication_unpublish_target_invalid' USING ERRCODE='23514';
            END IF;
            IF intent.evidence_json IS NOT NULL AND NOT ((intent.evidence_json::jsonb->>'operationId'=intent.id::text
                AND intent.evidence_json::jsonb->>'runtimeInstanceId'=intent.runtime_instance_id
                AND intent.evidence_json::jsonb->>'previousGeneration'=intent.previous_generation
                AND intent.evidence_json::jsonb->>'targetGeneration'=intent.target_generation
                AND intent.evidence_json::jsonb->>'topologySha256'=intent.topology_sha256
                AND intent.evidence_json::jsonb->>'outcome'=intent.state) IS TRUE) THEN
                RAISE EXCEPTION 'website_publication_evidence_binding_required' USING ERRCODE='23514';
            END IF;
            RETURN NEW;
        END $$;
        CREATE CONSTRAINT TRIGGER whaledeck_website_publication_binding AFTER INSERT OR UPDATE ON website_publication_intents
            DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION whaledeck_website_publication_binding();

        CREATE FUNCTION whaledeck_website_published_site_guard() RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE intent website_publication_intents%ROWTYPE;
        BEGIN
            IF TG_OP='DELETE' THEN RAISE EXCEPTION 'website_published_site_tombstone_required' USING ERRCODE='23514'; END IF;
            IF TG_OP='UPDATE' AND (NEW.site_id<>OLD.site_id OR NEW.version<>OLD.version+1 OR NEW.updated_at_utc<OLD.updated_at_utc) THEN
                RAISE EXCEPTION 'website_published_site_version_invalid' USING ERRCODE='23514';
            END IF;
            SELECT * INTO STRICT intent FROM website_publication_intents WHERE id=NEW.last_intent_id;
            IF NOT ((intent.state='Applied' AND intent.site_id=NEW.site_id AND intent.draft_revision_id=NEW.draft_revision_id
                AND NEW.version=intent.expected_published_version+1 AND NEW.host_published_version=intent.expected_host_version+1
                AND NEW.is_active=(intent.action='Publish') AND NEW.updated_at_utc=intent.completed_at_utc) IS TRUE) THEN
                RAISE EXCEPTION 'website_published_site_confirmation_required' USING ERRCODE='23514';
            END IF;
            RETURN NEW;
        END $$;
        CREATE TRIGGER whaledeck_website_published_site_delete BEFORE DELETE ON website_published_sites
            FOR EACH ROW EXECUTE FUNCTION whaledeck_website_published_site_guard();
        CREATE CONSTRAINT TRIGGER whaledeck_website_published_site_binding AFTER INSERT OR UPDATE ON website_published_sites
            DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION whaledeck_website_published_site_guard();

        CREATE FUNCTION whaledeck_website_publication_draft_guard() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            PERFORM pg_advisory_xact_lock(41307401);
            IF NEW.state='DeletedDraft' AND (EXISTS (SELECT 1 FROM website_published_sites WHERE site_id=NEW.id AND is_active)
                OR EXISTS (SELECT 1 FROM website_publication_intents WHERE site_id=NEW.id AND completed_at_utc IS NULL)) THEN
                RAISE EXCEPTION 'website_draft_publication_still_active' USING ERRCODE='23514';
            END IF;
            RETURN NEW;
        END $$;
        CREATE TRIGGER whaledeck_website_publication_draft_guard BEFORE UPDATE ON website_drafts
            FOR EACH ROW EXECUTE FUNCTION whaledeck_website_publication_draft_guard();
        """;

    internal const string DownGuard = """
        DO $$ BEGIN IF EXISTS(SELECT 1 FROM website_publication_intents) OR EXISTS(SELECT 1 FROM website_publication_events)
            OR EXISTS(SELECT 1 FROM website_published_sites) OR EXISTS(SELECT 1 FROM website_publication_host WHERE runtime_instance_id IS NOT NULL)
            THEN RAISE EXCEPTION 'website_publication_downgrade_requires_empty_history'; END IF; END $$;
        DROP TRIGGER whaledeck_website_publication_draft_guard ON website_drafts;
        DROP FUNCTION whaledeck_website_publication_draft_guard();
        DROP TRIGGER whaledeck_website_published_site_binding ON website_published_sites;
        DROP TRIGGER whaledeck_website_published_site_delete ON website_published_sites;
        DROP FUNCTION whaledeck_website_published_site_guard();
        DROP TRIGGER whaledeck_website_publication_binding ON website_publication_intents;
        DROP FUNCTION whaledeck_website_publication_binding();
        DROP TRIGGER whaledeck_website_publication_host_binding ON website_publication_host;
        DROP FUNCTION whaledeck_website_publication_host_binding();
        DROP TRIGGER whaledeck_website_publication_host_guard ON website_publication_host;
        DROP FUNCTION whaledeck_website_publication_host_guard();
        DROP TRIGGER whaledeck_website_publication_event_binding ON website_publication_events;
        DROP TRIGGER whaledeck_website_publication_event_immutable ON website_publication_events;
        DROP FUNCTION whaledeck_website_publication_event_guard();
        DROP TRIGGER whaledeck_website_publication_intent_guard ON website_publication_intents;
        DROP FUNCTION whaledeck_website_publication_intent_guard();
        """;
}
