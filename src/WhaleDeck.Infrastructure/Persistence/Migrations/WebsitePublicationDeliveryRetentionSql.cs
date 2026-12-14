namespace WhaleDeck.Infrastructure.Persistence.Migrations;

internal static class WebsitePublicationDeliveryRetentionSql
{
    internal const string Up = """
        CREATE FUNCTION website_delivery_retirable(candidate uuid) RETURNS boolean LANGUAGE sql VOLATILE AS $$
          SELECT EXISTS (
            SELECT 1 FROM website_publication_plans p WHERE p.id=candidate
              AND NOT EXISTS (SELECT 1 FROM website_publication_host h WHERE h.active_intent_id=p.id)
              AND (
                (p.state IN ('Ready','Expired')
                  AND NOT EXISTS (SELECT 1 FROM website_publication_intents i WHERE i.id=p.id)
                  AND NOT EXISTS (SELECT 1 FROM operation_jobs j WHERE j.id=p.id))
                OR (p.state='Registered' AND EXISTS (
                  SELECT 1 FROM website_publication_intents i JOIN operation_jobs j ON j.id=i.id
                  WHERE i.id=p.id AND i.completed_at_utc IS NOT NULL AND j.completed_at_utc IS NOT NULL
                    AND ((i.state='Applied' AND j.state='Succeeded') OR (i.state='Restored' AND j.state='Failed')
                      OR (i.state='Cancelled' AND j.state='Cancelled'))))
              ));
        $$;

        CREATE FUNCTION guard_website_delivery_retirement() RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE d website_publication_deliveries;
        BEGIN
          IF TG_OP <> 'INSERT' THEN RAISE EXCEPTION 'website_delivery_retirement_immutable' USING ERRCODE='23514'; END IF;
          SELECT * INTO d FROM website_publication_deliveries WHERE plan_id=NEW.plan_id;
          IF NOT FOUND OR NEW.envelope_sha256<>d.envelope_sha256 OR NEW.created_at_utc<>d.created_at_utc OR
             NEW.expires_at_utc<>d.expires_at_utc OR NEW.retired_at_utc<d.expires_at_utc OR NEW.retired_at_utc>clock_timestamp() OR
             d.expires_at_utc>statement_timestamp() OR NOT website_delivery_retirable(NEW.plan_id) THEN
            RAISE EXCEPTION 'website_delivery_retirement_binding_invalid' USING ERRCODE='23514';
          END IF;
          RETURN NEW;
        END $$;
        CREATE TRIGGER website_delivery_retirement_guard BEFORE INSERT OR UPDATE OR DELETE ON website_publication_delivery_retirements
          FOR EACH ROW EXECUTE FUNCTION guard_website_delivery_retirement();

        CREATE FUNCTION bind_website_delivery_retirement() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
          IF EXISTS (SELECT 1 FROM website_publication_deliveries WHERE plan_id=NEW.plan_id) OR NOT EXISTS (
            SELECT 1 FROM audit_events a WHERE a.id=NEW.audit_event_id AND a.actor_subject='system:website-delivery-retention'
              AND a.action='websites.publication.delivery.retire' AND a.target_type='WebsitePublicationPlan'
              AND a.target_id=NEW.plan_id::text AND a.result='Retired' AND a.trace_id='website-delivery-retention'
              AND a.occurred_at_utc=NEW.retired_at_utc AND a.detail_json->>'envelopeSha256'=NEW.envelope_sha256
              AND a.detail_json->>'reason'='ExpiredInactive') THEN
            RAISE EXCEPTION 'website_delivery_retirement_receipt_invalid' USING ERRCODE='23514';
          END IF;
          RETURN NEW;
        END $$;
        CREATE CONSTRAINT TRIGGER website_delivery_retirement_binding AFTER INSERT ON website_publication_delivery_retirements
          DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION bind_website_delivery_retirement();

        CREATE FUNCTION guard_website_delivery_retirement_audit() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
          IF EXISTS (SELECT 1 FROM website_publication_delivery_retirements WHERE audit_event_id=OLD.id) THEN
            RAISE EXCEPTION 'website_delivery_retirement_audit_immutable' USING ERRCODE='23514';
          END IF;
          IF TG_OP='DELETE' THEN RETURN OLD; END IF;
          RETURN NEW;
        END $$;
        CREATE TRIGGER website_delivery_retirement_audit_guard BEFORE UPDATE OR DELETE ON audit_events
          FOR EACH ROW EXECUTE FUNCTION guard_website_delivery_retirement_audit();

        CREATE OR REPLACE FUNCTION guard_website_publication_delivery() RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE retired timestamptz; audit_id uuid;
        BEGIN
          PERFORM pg_advisory_xact_lock(41307401);
          IF TG_OP='UPDATE' THEN RAISE EXCEPTION 'website_publication_delivery_immutable' USING ERRCODE='23514'; END IF;
          IF TG_OP='INSERT' THEN
            IF EXISTS (SELECT 1 FROM website_publication_delivery_retirements WHERE plan_id=NEW.plan_id) THEN
              RAISE EXCEPTION 'website_publication_delivery_already_retired' USING ERRCODE='23514';
            END IF;
            IF (SELECT count(*) FROM website_publication_deliveries)>=4096 THEN
              RAISE EXCEPTION 'website_publication_delivery_retention_required' USING ERRCODE='23514';
            END IF;
            RETURN NEW;
          END IF;
          IF OLD.expires_at_utc>statement_timestamp() OR NOT website_delivery_retirable(OLD.plan_id) THEN
            RAISE EXCEPTION 'website_publication_delivery_not_retirable' USING ERRCODE='23514';
          END IF;
          IF current_setting('transaction_isolation')<>'read committed' THEN
            RAISE EXCEPTION 'website_delivery_retention_requires_read_committed' USING ERRCODE='25000';
          END IF;
          retired:=clock_timestamp(); audit_id:=gen_random_uuid();
          INSERT INTO audit_events(id,actor_subject,action,target_type,target_id,result,trace_id,detail_json,occurred_at_utc)
            VALUES (audit_id,'system:website-delivery-retention','websites.publication.delivery.retire','WebsitePublicationPlan',
              OLD.plan_id::text,'Retired','website-delivery-retention',
              jsonb_build_object('envelopeSha256',OLD.envelope_sha256,'reason','ExpiredInactive'),retired);
          INSERT INTO website_publication_delivery_retirements(plan_id,envelope_sha256,created_at_utc,expires_at_utc,retired_at_utc,audit_event_id)
            VALUES (OLD.plan_id,OLD.envelope_sha256,OLD.created_at_utc,OLD.expires_at_utc,retired,audit_id);
          RETURN OLD;
        END $$;

        CREATE FUNCTION retire_website_publication_deliveries(batch_size integer) RETURNS integer LANGUAGE plpgsql AS $$
        DECLARE candidate uuid; removed integer:=0;
        BEGIN
          IF batch_size<1 OR batch_size>256 OR batch_size IS NULL THEN
            RAISE EXCEPTION 'website_delivery_retention_batch_invalid' USING ERRCODE='22023';
          END IF;
          IF current_setting('transaction_isolation')<>'read committed' THEN
            RAISE EXCEPTION 'website_delivery_retention_requires_read_committed' USING ERRCODE='25000';
          END IF;
          PERFORM pg_advisory_xact_lock(41307401);
          FOR candidate IN SELECT d.plan_id FROM website_publication_deliveries d
            WHERE d.expires_at_utc<=statement_timestamp() AND website_delivery_retirable(d.plan_id)
            ORDER BY d.expires_at_utc,d.plan_id LIMIT batch_size FOR UPDATE OF d
          LOOP
            DELETE FROM website_publication_deliveries WHERE plan_id=candidate;
            removed:=removed+1;
          END LOOP;
          RETURN removed;
        END $$;
        """;

    internal const string Down = """
        DO $$ BEGIN
          IF EXISTS (SELECT 1 FROM website_publication_delivery_retirements) THEN
            RAISE EXCEPTION 'website_delivery_retirement_downgrade_requires_empty_history';
          END IF;
        END $$;
        DROP FUNCTION retire_website_publication_deliveries(integer);
        CREATE OR REPLACE FUNCTION guard_website_publication_delivery() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
          IF TG_OP<>'INSERT' THEN RAISE EXCEPTION 'website_publication_delivery_immutable' USING ERRCODE='23514'; END IF;
          PERFORM pg_advisory_xact_lock(41307401);
          IF (SELECT count(*) FROM website_publication_deliveries)>=4096 THEN
            RAISE EXCEPTION 'website_publication_delivery_retention_required' USING ERRCODE='23514';
          END IF;
          RETURN NEW;
        END $$;
        DROP TRIGGER website_delivery_retirement_binding ON website_publication_delivery_retirements;
        DROP TRIGGER website_delivery_retirement_audit_guard ON audit_events;
        DROP FUNCTION guard_website_delivery_retirement_audit();
        DROP FUNCTION bind_website_delivery_retirement();
        DROP TRIGGER website_delivery_retirement_guard ON website_publication_delivery_retirements;
        DROP FUNCTION guard_website_delivery_retirement();
        DROP FUNCTION website_delivery_retirable(uuid);
        """;
}
