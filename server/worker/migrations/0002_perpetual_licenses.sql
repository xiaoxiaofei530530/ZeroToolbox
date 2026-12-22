-- Perpetual licenses are represented explicitly. The positive duration_seconds
-- is only a storage placeholder for these rows and is never used for expiry.
ALTER TABLE licenses
  ADD COLUMN is_permanent INTEGER NOT NULL DEFAULT 0
  CHECK (is_permanent IN (0, 1));
