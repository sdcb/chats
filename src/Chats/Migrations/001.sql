CREATE TABLE users (
    id INTEGER PRIMARY KEY,
    name TEXT UNIQUE NOT NULL,
    enabled INTEGER NOT NULL DEFAULT 1,
    balance INTEGER NOT NULL DEFAULT 0,
    unlimited INTEGER NOT NULL DEFAULT 0,
    password TEXT,
    admin INTEGER NOT NULL DEFAULT 0,
    remainder INTEGER NOT NULL DEFAULT 0,
    email TEXT
);

CREATE TABLE api_keys (
    id INTEGER PRIMARY KEY,
    user_id INTEGER NOT NULL REFERENCES users,
    name TEXT NOT NULL,
    prefix TEXT NOT NULL,
    digest TEXT UNIQUE NOT NULL,
    enabled INTEGER NOT NULL DEFAULT 1,
    expires INTEGER,
    models TEXT,
    budget INTEGER,
    imported INTEGER NOT NULL DEFAULT 0
);

CREATE TABLE channels (
    id INTEGER PRIMARY KEY,
    name TEXT UNIQUE NOT NULL,
    base_url TEXT NOT NULL,
    secret TEXT NOT NULL,
    enabled INTEGER NOT NULL DEFAULT 1,
    protocols TEXT NOT NULL DEFAULT 'chat,chat-stream',
    timeout INTEGER NOT NULL DEFAULT 120,
    retry INTEGER NOT NULL DEFAULT 0,
    maintenance INTEGER NOT NULL DEFAULT 0,
    health_url TEXT,
    capability_revision INTEGER NOT NULL DEFAULT 0
);

CREATE TABLE models (
    id INTEGER PRIMARY KEY,
    name TEXT UNIQUE NOT NULL,
    input_price INTEGER NOT NULL DEFAULT 0,
    output_price INTEGER NOT NULL DEFAULT 0,
    enabled INTEGER NOT NULL DEFAULT 1,
    rates TEXT,
    context INTEGER NOT NULL DEFAULT 0,
    display TEXT
);

CREATE TABLE channel_models (
    model_id INTEGER NOT NULL REFERENCES models,
    channel_id INTEGER NOT NULL REFERENCES channels,
    upstream TEXT NOT NULL,
    priority INTEGER NOT NULL,
    weight INTEGER NOT NULL DEFAULT 1,
    protocols TEXT NOT NULL DEFAULT '',
    rates TEXT,
    PRIMARY KEY(model_id,channel_id)
);

CREATE TABLE usage_logs (
    id INTEGER PRIMARY KEY,
    created INTEGER NOT NULL,
    user_id INTEGER NOT NULL REFERENCES users,
    key_id INTEGER REFERENCES api_keys,
    model TEXT NOT NULL,
    channel TEXT NOT NULL,
    status INTEGER NOT NULL,
    duration_ms INTEGER NOT NULL,
    ttft_ms INTEGER,
    input INTEGER,
    output INTEGER,
    cost INTEGER NOT NULL,
    stream INTEGER NOT NULL
);

CREATE INDEX usage_by_time ON usage_logs(created DESC,id DESC);

CREATE INDEX usage_by_user ON usage_logs(user_id,created DESC);

CREATE TABLE ledger (
    id INTEGER PRIMARY KEY,
    user_id INTEGER NOT NULL REFERENCES users,
    created INTEGER NOT NULL,
    delta INTEGER NOT NULL,
    balance INTEGER NOT NULL,
    usage_id INTEGER UNIQUE REFERENCES usage_logs,
    reason TEXT NOT NULL
);

CREATE INDEX ledger_by_user ON ledger(user_id,id DESC);

CREATE TABLE hourly (
    hour INTEGER PRIMARY KEY,
    requests INTEGER NOT NULL,
    errors INTEGER NOT NULL,
    input INTEGER NOT NULL,
    output INTEGER NOT NULL,
    cost INTEGER NOT NULL,
    duration_ms INTEGER NOT NULL
);

CREATE TABLE sessions (
    digest TEXT PRIMARY KEY,
    user_id INTEGER NOT NULL REFERENCES users,
    expires INTEGER NOT NULL
);

CREATE INDEX session_user ON sessions(user_id);

CREATE TABLE audit (
    id INTEGER PRIMARY KEY,
    created INTEGER NOT NULL,
    actor INTEGER NOT NULL,
    action TEXT NOT NULL,
    target INTEGER NOT NULL
);

CREATE TABLE grants (
    model_id INTEGER NOT NULL REFERENCES models,
    user_id INTEGER NOT NULL REFERENCES users,
    PRIMARY KEY(model_id,user_id)
);

CREATE TABLE policies (
    scope TEXT NOT NULL,
    target INTEGER NOT NULL,
    capacity INTEGER NOT NULL,
    mode TEXT NOT NULL,
    fair INTEGER NOT NULL,
    PRIMARY KEY(scope,target)
);

CREATE TABLE decisions (
    id INTEGER PRIMARY KEY,
    created INTEGER NOT NULL,
    request TEXT NOT NULL,
    user_id INTEGER NOT NULL,
    scope TEXT NOT NULL,
    target INTEGER NOT NULL,
    mode TEXT NOT NULL,
    active INTEGER NOT NULL,
    capacity INTEGER NOT NULL
);

CREATE INDEX decision_time ON decisions(created);

CREATE TABLE requests (
    request TEXT PRIMARY KEY,
    user_id INTEGER NOT NULL REFERENCES users,
    created INTEGER NOT NULL,
    protocol TEXT NOT NULL,
    state TEXT NOT NULL,
    reserved INTEGER NOT NULL,
    pricing TEXT NOT NULL,
    usage_id INTEGER UNIQUE REFERENCES usage_logs,
    cached INTEGER NOT NULL DEFAULT 0,
    written INTEGER NOT NULL DEFAULT 0,
    expense INTEGER NOT NULL DEFAULT 0,
    retries INTEGER NOT NULL DEFAULT 0,
    queue_ms INTEGER NOT NULL DEFAULT 0,
    model TEXT NOT NULL,
    channel TEXT NOT NULL,
    key_id INTEGER,
    evidence TEXT NOT NULL DEFAULT 'upstream'
);

CREATE INDEX pending ON requests(user_id,state);
CREATE INDEX holds_by_key ON requests(key_id,state);

CREATE INDEX request_time ON requests(created);

CREATE TABLE attempts (
    request TEXT NOT NULL REFERENCES requests,
    attempt INTEGER NOT NULL,
    channel TEXT NOT NULL,
    status INTEGER NOT NULL,
    elapsed INTEGER NOT NULL,
    PRIMARY KEY(request,attempt)
);

CREATE TABLE daily (
    day INTEGER PRIMARY KEY,
    requests INTEGER NOT NULL,
    errors INTEGER NOT NULL,
    input INTEGER NOT NULL,
    output INTEGER NOT NULL,
    cost INTEGER NOT NULL,
    duration_ms INTEGER NOT NULL
);

CREATE INDEX request_state_created ON requests(state,created)
WHERE state='active' OR state='pending';

CREATE TABLE pools (
    name TEXT PRIMARY KEY,
    config TEXT NOT NULL
);

CREATE TABLE probes (
    channel INTEGER NOT NULL REFERENCES channels,
    protocol TEXT NOT NULL,
    created INTEGER NOT NULL,
    status INTEGER NOT NULL,
    latency INTEGER NOT NULL,
    detail TEXT NOT NULL,
    PRIMARY KEY(channel,protocol)
);

CREATE TABLE preferences (
    name TEXT PRIMARY KEY,
    value TEXT NOT NULL
);

CREATE TABLE imports (
    source TEXT NOT NULL,
    kind TEXT NOT NULL,
    old_id INTEGER NOT NULL,
    new_id INTEGER NOT NULL,
    PRIMARY KEY(source,kind,old_id)
);

CREATE INDEX decision_request ON decisions(request);

CREATE INDEX audit_time ON audit(created);

CREATE TABLE capabilities (
    channel INTEGER NOT NULL REFERENCES channels(id),
    upstream TEXT NOT NULL,
    capability TEXT NOT NULL,
    detected TEXT NOT NULL DEFAULT 'unknown',
    status INTEGER,
    latency INTEGER,
    checked INTEGER,
    applied INTEGER,
    override TEXT NOT NULL DEFAULT 'auto',
    PRIMARY KEY(channel,upstream,capability)
);

CREATE TRIGGER reset_capabilities AFTER UPDATE OF base_url,secret ON channels
WHEN NEW.base_url<>OLD.base_url OR NEW.secret IS NOT OLD.secret BEGIN
 DELETE FROM capabilities WHERE channel=NEW.id;
 DELETE FROM probes WHERE channel=NEW.id;
 UPDATE channels SET capability_revision=capability_revision+1 WHERE id=NEW.id;
END;

CREATE TRIGGER revise_protocols AFTER UPDATE OF protocols ON channels WHEN NEW.protocols<>OLD.protocols BEGIN
 UPDATE channels SET capability_revision=capability_revision+1 WHERE id=NEW.id;
END;

INSERT INTO users(name,unlimited,admin) VALUES('Admin',1,1);
