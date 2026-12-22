PRAGMA foreign_keys = ON;

CREATE TABLE IF NOT EXISTS licenses (
  id TEXT PRIMARY KEY,
  code_hash TEXT NOT NULL UNIQUE,
  duration_seconds INTEGER NOT NULL CHECK (duration_seconds > 0),
  status TEXT NOT NULL DEFAULT 'unused'
    CHECK (status IN ('unused', 'bound', 'unbound', 'revoked')),
  install_id TEXT,
  token_hash TEXT,
  activated_at INTEGER,
  expires_at INTEGER,
  created_at INTEGER NOT NULL,
  last_seen_at INTEGER,
  revoked_at INTEGER,
  unbind_count INTEGER NOT NULL DEFAULT 0 CHECK (unbind_count >= 0)
);

CREATE UNIQUE INDEX IF NOT EXISTS idx_licenses_token_hash
  ON licenses(token_hash) WHERE token_hash IS NOT NULL;
CREATE INDEX IF NOT EXISTS idx_licenses_install_id
  ON licenses(install_id) WHERE install_id IS NOT NULL;

CREATE TABLE IF NOT EXISTS releases (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  platform TEXT NOT NULL,
  version TEXT NOT NULL,
  major INTEGER NOT NULL CHECK (major >= 0),
  minor INTEGER NOT NULL CHECK (minor >= 0),
  patch INTEGER NOT NULL CHECK (patch >= 0),
  url TEXT NOT NULL,
  size INTEGER NOT NULL CHECK (size > 0),
  sha256 TEXT NOT NULL,
  min_version TEXT NOT NULL,
  mandatory INTEGER NOT NULL CHECK (mandatory IN (0, 1)),
  published_at TEXT NOT NULL,
  key_id TEXT NOT NULL,
  signature TEXT NOT NULL,
  manifest_json TEXT NOT NULL,
  status TEXT NOT NULL DEFAULT 'active'
    CHECK (status IN ('active', 'withdrawn')),
  created_at INTEGER NOT NULL,
  withdrawn_at INTEGER,
  UNIQUE (platform, version)
);

CREATE INDEX IF NOT EXISTS idx_releases_latest_active
  ON releases(platform, status, major DESC, minor DESC, patch DESC);

CREATE TABLE IF NOT EXISTS audit_events (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  ts INTEGER NOT NULL,
  event TEXT NOT NULL,
  license_id TEXT,
  detail TEXT
);

CREATE INDEX IF NOT EXISTS idx_audit_ts ON audit_events(ts);
