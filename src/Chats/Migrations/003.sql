-- NULL follows the default visibility of unrestricted models.
ALTER TABLE models ADD COLUMN description TEXT;
ALTER TABLE models ADD COLUMN listed INTEGER CHECK (listed IN (0,1));
