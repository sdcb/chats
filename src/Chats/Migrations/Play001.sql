CREATE TABLE conversations(id TEXT PRIMARY KEY,user_id INTEGER NOT NULL,title TEXT NOT NULL,updated INTEGER NOT NULL,head TEXT,settings TEXT NOT NULL);
CREATE INDEX by_owner ON conversations(user_id,updated DESC);
CREATE TABLE messages(id TEXT PRIMARY KEY,conversation TEXT NOT NULL REFERENCES conversations ON DELETE CASCADE,parent TEXT REFERENCES messages,role TEXT NOT NULL,parts TEXT NOT NULL,model TEXT,created INTEGER NOT NULL,request TEXT,complete INTEGER NOT NULL);
CREATE INDEX by_conversation ON messages(conversation,created);
