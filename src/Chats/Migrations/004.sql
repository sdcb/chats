-- Retire the separate pause flag without putting offline channels back in service.
UPDATE channels SET enabled=0, capability_revision=capability_revision+1 WHERE maintenance;
ALTER TABLE channels DROP COLUMN maintenance;
