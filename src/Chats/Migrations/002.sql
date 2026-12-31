ALTER TABLE api_keys ADD COLUMN protected_key TEXT;
ALTER TABLE api_keys ADD COLUMN suffix TEXT;
ALTER TABLE api_keys ADD COLUMN created INTEGER;
ALTER TABLE api_keys ADD COLUMN deleted INTEGER;
ALTER TABLE api_keys ADD COLUMN restricted INTEGER NOT NULL DEFAULT 0;
CREATE INDEX keys_owner ON api_keys(user_id,id) WHERE deleted IS NULL;

ALTER TABLE usage_logs ADD COLUMN reference TEXT;
ALTER TABLE usage_logs ADD COLUMN kind TEXT;
ALTER TABLE usage_logs ADD COLUMN hits INTEGER NOT NULL DEFAULT 0;
ALTER TABLE usage_logs ADD COLUMN writes INTEGER NOT NULL DEFAULT 0;
ALTER TABLE usage_logs ADD COLUMN saved INTEGER;
ALTER TABLE usage_logs ADD COLUMN source_id INTEGER;
ALTER TABLE usage_logs ADD COLUMN retired_key INTEGER;
UPDATE usage_logs AS l SET (reference,kind,hits,writes)=(SELECT request,protocol,cached,written FROM requests WHERE usage_id=l.id)
WHERE EXISTS(SELECT 1 FROM requests WHERE usage_id=l.id);
CREATE INDEX usage_ref ON usage_logs(reference);
CREATE INDEX usage_owner_page ON usage_logs(user_id,created DESC,id DESC);
CREATE INDEX usage_key_page ON usage_logs(user_id,key_id,created DESC,id DESC);
CREATE INDEX usage_model_page ON usage_logs(model,created DESC,id DESC);
CREATE INDEX usage_channel_page ON usage_logs(channel,created DESC,id DESC);
CREATE INDEX ledger_owner_page ON ledger(user_id,created DESC,id DESC);
CREATE INDEX ledger_page ON ledger(created DESC,id DESC);

CREATE TABLE activity(
    bucket INTEGER NOT NULL, owner INTEGER NOT NULL, token INTEGER NOT NULL,
    model TEXT NOT NULL, channel TEXT NOT NULL, kind TEXT NOT NULL,
    calls INTEGER NOT NULL, errors INTEGER NOT NULL, input INTEGER NOT NULL,
    output INTEGER NOT NULL, hits INTEGER NOT NULL, writes INTEGER NOT NULL,
    cost INTEGER NOT NULL, saved INTEGER NOT NULL, known INTEGER NOT NULL,
    latency INTEGER NOT NULL, samples INTEGER NOT NULL, decode_ms INTEGER NOT NULL,
    generated INTEGER NOT NULL, latest INTEGER NOT NULL,
    PRIMARY KEY(owner,bucket,token,model,channel,kind)
) WITHOUT ROWID;
CREATE INDEX activity_bucket ON activity(bucket);
CREATE VIEW activity_source AS SELECT created/3600*3600 AS bucket,user_id AS owner,coalesce(key_id,0) AS token,model,channel,coalesce(kind,'') AS kind,
    1 AS calls,status>=400 AS errors,coalesce(input,0) AS input,coalesce(output,0) AS output,hits,writes,cost,coalesce(saved,0) AS saved,saved IS NOT NULL AS known,
    coalesce(ttft_ms,0) AS latency,ttft_ms IS NOT NULL AS samples,
    CASE WHEN duration_ms>ttft_ms AND output>1 THEN duration_ms-ttft_ms ELSE 0 END AS decode_ms,
    CASE WHEN duration_ms>ttft_ms AND output>1 THEN output-1 ELSE 0 END AS generated,created AS latest,id FROM usage_logs;
CREATE VIEW activity_totals AS SELECT bucket,owner,token,model,channel,kind,count(*),sum(errors),sum(input),sum(output),sum(hits),sum(writes),sum(cost),sum(saved),sum(known),sum(latency),sum(samples),sum(decode_ms),sum(generated),max(latest)
FROM activity_source GROUP BY owner,bucket,token,model,channel,kind;
INSERT INTO activity SELECT * FROM activity_totals;
CREATE TRIGGER activity_insert AFTER INSERT ON usage_logs BEGIN
    INSERT INTO activity SELECT bucket,owner,token,model,channel,kind,calls,errors,input,output,hits,writes,cost,saved,known,latency,samples,decode_ms,generated,latest FROM activity_source WHERE id=NEW.id
    ON CONFLICT DO UPDATE SET calls=calls+1,errors=errors+excluded.errors,input=input+excluded.input,output=output+excluded.output,
        hits=hits+excluded.hits,writes=writes+excluded.writes,cost=cost+excluded.cost,saved=saved+excluded.saved,known=known+excluded.known,
        latency=latency+excluded.latency,samples=samples+excluded.samples,decode_ms=decode_ms+excluded.decode_ms,generated=generated+excluded.generated,latest=max(latest,excluded.latest);
END;
CREATE TRIGGER activity_cost AFTER UPDATE OF cost ON usage_logs BEGIN
    UPDATE activity SET cost=cost+NEW.cost-OLD.cost WHERE owner=NEW.user_id AND bucket=NEW.created/3600*3600 AND token=coalesce(NEW.key_id,0) AND model=NEW.model AND channel=NEW.channel AND kind=coalesce(NEW.kind,'');
END;
