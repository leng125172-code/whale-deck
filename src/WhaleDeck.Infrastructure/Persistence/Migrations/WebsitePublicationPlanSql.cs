namespace WhaleDeck.Infrastructure.Persistence.Migrations;

internal static class WebsitePublicationPlanSql
{
    internal const string Create = """
        CREATE FUNCTION guard_website_publication_plan() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
          IF TG_OP='DELETE' THEN RAISE EXCEPTION 'website_publication_plan_history_immutable'; END IF;
          IF TG_OP='INSERT' THEN
            IF NEW.state <> 'Ready' OR NEW.settled_at_utc IS NOT NULL THEN RAISE EXCEPTION 'website_publication_plan_initial_state'; END IF;
          ELSE
            IF (to_jsonb(NEW)-ARRAY['state','settled_at_utc']) IS DISTINCT FROM (to_jsonb(OLD)-ARRAY['state','settled_at_utc'])
              OR OLD.state <> 'Ready' OR NEW.state NOT IN ('Registered','Expired') THEN
              RAISE EXCEPTION 'website_publication_plan_transition_invalid';
            END IF;
          END IF;
          IF ((NEW.plan_json::jsonb->>'id')::uuid = NEW.id AND (NEW.plan_json::jsonb->>'siteId')::uuid = NEW.site_id
            AND (NEW.plan_json::jsonb->>'key')::uuid = NEW.idempotency_key AND NEW.plan_json::jsonb->>'actorSubject' = NEW.actor_subject
            AND NEW.plan_json::jsonb->>'loginBinding' = NEW.login_binding) IS NOT TRUE THEN
            RAISE EXCEPTION 'website_publication_plan_binding_invalid';
          END IF;
          RETURN NEW;
        END $$;
        CREATE TRIGGER website_publication_plan_guard BEFORE INSERT OR UPDATE OR DELETE ON website_publication_plans
          FOR EACH ROW EXECUTE FUNCTION guard_website_publication_plan();

        CREATE FUNCTION bind_website_publication_plan() RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE p website_publication_plans; i website_publication_intents; a jsonb;
        BEGIN
          SELECT * INTO p FROM website_publication_plans WHERE id=NEW.id;
          IF NOT FOUND THEN RETURN NULL; END IF;
          SELECT * INTO i FROM website_publication_intents WHERE id=p.id;
          IF p.state <> 'Registered' THEN
            IF FOUND THEN RAISE EXCEPTION 'website_publication_unconfirmed_intent'; END IF;
            RETURN NULL;
          END IF;
          a := p.plan_json::jsonb;
          IF (i.id=p.id AND i.site_id=p.site_id AND i.actor_subject=p.actor_subject AND i.login_binding=p.login_binding
            AND i.idempotency_key=p.idempotency_key AND i.request_sha256=p.request_sha256
            AND i.draft_revision_id=(a->>'revisionId')::uuid AND i.previous_generation=a->>'previousGeneration'
            AND i.target_generation=a->>'targetGeneration' AND i.before_sha256=a->>'beforeSha256' AND i.target_sha256=a->>'targetSha256'
            AND i.host_resource_id=a->>'hostResourceId' AND i.content_root_id=a->>'contentRootId' AND i.runtime_instance_id=a->>'instanceId'
            AND i.topology_sha256=a->>'topologySha256' AND i.expected_host_version=(a->>'hostVersion')::bigint
            AND i.expected_published_version=(a->>'publishedVersion')::bigint AND i.action=a->>'action'
            AND i.created_at_utc>=p.created_at_utc AND i.created_at_utc<p.expires_at_utc
            AND p.settled_at_utc>=i.created_at_utc) IS NOT TRUE THEN
            RAISE EXCEPTION 'website_publication_plan_registration_mismatch';
          END IF;
          RETURN NULL;
        END $$;
        CREATE CONSTRAINT TRIGGER website_publication_plan_binding AFTER INSERT OR UPDATE ON website_publication_plans
          DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION bind_website_publication_plan();
        CREATE CONSTRAINT TRIGGER website_publication_intent_approval AFTER INSERT OR UPDATE ON website_publication_intents
          DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION bind_website_publication_plan();
        """;
    internal const string DownGuard = """
        DO $$ BEGIN
          IF EXISTS (SELECT 1 FROM website_publication_plans) THEN
            RAISE EXCEPTION 'website_publication_plan_downgrade_requires_empty_history';
          END IF;
        END $$;
        DROP TRIGGER website_publication_intent_approval ON website_publication_intents;
        DROP TRIGGER website_publication_plan_binding ON website_publication_plans;
        DROP TRIGGER website_publication_plan_guard ON website_publication_plans;
        DROP FUNCTION bind_website_publication_plan();
        DROP FUNCTION guard_website_publication_plan();
        """;
}
