-- Keep existing positive channel defaults. Missing capabilities now use automatic routing.
ALTER TABLE capabilities DROP COLUMN applied;

-- Changing credentials invalidates observations, but must not lift an explicit prohibition.
DROP TRIGGER reset_capabilities;
CREATE TRIGGER reset_capabilities AFTER UPDATE OF base_url,secret ON channels
WHEN NEW.base_url<>OLD.base_url OR NEW.secret IS NOT OLD.secret BEGIN
 DELETE FROM capabilities WHERE channel=NEW.id AND override='auto';
 UPDATE capabilities SET detected='unknown',status=NULL,latency=NULL,checked=NULL,diagnostic=NULL WHERE channel=NEW.id;
 DELETE FROM probes WHERE channel=NEW.id;
 UPDATE channels SET capability_revision=capability_revision+1 WHERE id=NEW.id;
END;
