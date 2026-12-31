ALTER TABLE channels ADD COLUMN maintenance INTEGER NOT NULL DEFAULT 0;
ALTER TABLE channels ADD COLUMN health_url TEXT;
ALTER TABLE api_keys ADD COLUMN models TEXT;
ALTER TABLE api_keys ADD COLUMN budget INTEGER;
ALTER TABLE api_keys ADD COLUMN imported INTEGER NOT NULL DEFAULT 0;
ALTER TABLE requests ADD COLUMN evidence TEXT NOT NULL DEFAULT 'upstream';
CREATE TABLE pools(name TEXT PRIMARY KEY, config TEXT NOT NULL);
CREATE TABLE probes(channel INTEGER NOT NULL REFERENCES channels, protocol TEXT NOT NULL, created INTEGER NOT NULL,
    status INTEGER NOT NULL, latency INTEGER NOT NULL, detail TEXT NOT NULL, PRIMARY KEY(channel,protocol));
CREATE TABLE preferences(name TEXT PRIMARY KEY,value TEXT NOT NULL);
CREATE TABLE imports(source TEXT NOT NULL,kind TEXT NOT NULL,old_id INTEGER NOT NULL,new_id INTEGER NOT NULL,
 PRIMARY KEY(source,kind,old_id));
CREATE INDEX decision_request ON decisions(request);
CREATE INDEX audit_time ON audit(created);
