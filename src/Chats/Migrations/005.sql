-- Only normalized diagnostics, never raw upstream responses.
ALTER TABLE capabilities ADD COLUMN diagnostic TEXT;
ALTER TABLE probes ADD COLUMN diagnostic TEXT;
