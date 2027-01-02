-- The old admin bit cannot distinguish operators from additional owners.
ALTER TABLE users ADD COLUMN role INTEGER NOT NULL DEFAULT 1
    CHECK (role IN (1,10,100));
UPDATE users SET role=CASE WHEN id=1 THEN 100 WHEN admin=1 THEN 10 ELSE 1 END;
ALTER TABLE users DROP COLUMN admin;
