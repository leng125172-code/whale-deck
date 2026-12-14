namespace WhaleDeck.Infrastructure.Persistence.Migrations;

internal static class WebsitePublicationDeliverySql
{
    internal const string Up = """
        CREATE FUNCTION guard_website_publication_delivery() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
          IF TG_OP <> 'INSERT' THEN
            RAISE EXCEPTION 'website_publication_delivery_immutable' USING ERRCODE='23514';
          END IF;
          PERFORM pg_advisory_xact_lock(41307401);
          IF (SELECT count(*) FROM website_publication_deliveries) >= 4096 THEN
            RAISE EXCEPTION 'website_publication_delivery_retention_required' USING ERRCODE='23514';
          END IF;
          RETURN NEW;
        END $$;
        CREATE TRIGGER website_publication_delivery_guard BEFORE INSERT OR UPDATE OR DELETE ON website_publication_deliveries
          FOR EACH ROW EXECUTE FUNCTION guard_website_publication_delivery();

        CREATE FUNCTION bind_website_publication_delivery() RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE p website_publication_plans; e jsonb; b jsonb; a jsonb; expected jsonb;
        BEGIN
          SELECT * INTO p FROM website_publication_plans WHERE id=NEW.plan_id;
          IF NOT FOUND THEN RAISE EXCEPTION 'website_publication_delivery_plan_missing' USING ERRCODE='23514'; END IF;
          a := p.plan_json::jsonb; e := NEW.envelope_json::jsonb; b := e->'binding';
          IF p.state <> 'Ready' OR a->>'action' IS DISTINCT FROM 'Publish' OR jsonb_typeof(a->'tls') IS DISTINCT FROM 'object'
             OR jsonb_typeof(b) IS DISTINCT FROM 'object' OR (SELECT count(*) FROM jsonb_object_keys(e)) <> 3
             OR NOT e ?& ARRAY['binding','certificateChainPem','ciphertext']
             OR NEW.created_at_utc <> p.created_at_utc OR NEW.expires_at_utc <> p.expires_at_utc THEN
            RAISE EXCEPTION 'website_publication_delivery_plan_mismatch' USING ERRCODE='23514';
          END IF;
          expected := jsonb_build_object(
            'owner',p.actor_subject,'loginBinding',p.login_binding,'operationId',p.id::text,
            'requestSha256',p.request_sha256,'planSha256',p.plan_sha256,
            'hostResourceId',a->'hostResourceId','contentRootId',a->'contentRootId','instanceId',a->'instanceId',
            'topologySha256',a->'topologySha256','targetGeneration',a->'targetGeneration',
            'certificateId',a#>'{tls,certificateId}','certificateVersion',a#>'{tls,certificateVersion}',
            'publicSha256',a#>'{tls,publicSha256}');
          IF (b - 'issuedAtUtc' - 'expiresAtUtc') IS DISTINCT FROM expected OR
             ((b->>'issuedAtUtc')::timestamptz = p.created_at_utc AND (b->>'expiresAtUtc')::timestamptz = p.expires_at_utc) IS NOT TRUE OR
             jsonb_typeof(e->'certificateChainPem') IS DISTINCT FROM 'string' OR
             length(e->>'certificateChainPem') NOT BETWEEN 1 AND 1048576 OR
             position('-----BEGIN CERTIFICATE-----' in e->>'certificateChainPem') <> 1 OR
             position('PRIVATE KEY' in e->>'certificateChainPem') <> 0 OR
             jsonb_typeof(e->'ciphertext') IS DISTINCT FROM 'string' OR
             length(e->>'ciphertext') NOT BETWEEN 40 AND 22000 OR
             (e->>'ciphertext' ~ '^[A-Za-z0-9+/]+={0,2}$') IS NOT TRUE THEN
            RAISE EXCEPTION 'website_publication_delivery_binding_invalid' USING ERRCODE='23514';
          END IF;
          RETURN NEW;
        END $$;
        CREATE CONSTRAINT TRIGGER website_publication_delivery_binding AFTER INSERT ON website_publication_deliveries
          DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION bind_website_publication_delivery();

        CREATE FUNCTION require_website_publication_delivery() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
          IF NEW.state='Registered' AND NEW.plan_json::jsonb->>'action'='Publish' AND
             jsonb_typeof(NEW.plan_json::jsonb->'tls')='object' AND
             NOT EXISTS (SELECT 1 FROM website_publication_deliveries WHERE plan_id=NEW.id) THEN
            RAISE EXCEPTION 'website_publication_delivery_required' USING ERRCODE='23514';
          END IF;
          RETURN NEW;
        END $$;
        CREATE CONSTRAINT TRIGGER website_publication_plan_delivery AFTER INSERT OR UPDATE ON website_publication_plans
          DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION require_website_publication_delivery();
        """;

    internal const string Down = """
        DO $$ BEGIN
          IF EXISTS (SELECT 1 FROM website_publication_deliveries) THEN
            RAISE EXCEPTION 'website_publication_delivery_downgrade_requires_empty_history';
          END IF;
        END $$;
        DROP TRIGGER website_publication_plan_delivery ON website_publication_plans;
        DROP FUNCTION require_website_publication_delivery();
        DROP TRIGGER website_publication_delivery_binding ON website_publication_deliveries;
        DROP FUNCTION bind_website_publication_delivery();
        DROP TRIGGER website_publication_delivery_guard ON website_publication_deliveries;
        DROP FUNCTION guard_website_publication_delivery();
        """;
}
