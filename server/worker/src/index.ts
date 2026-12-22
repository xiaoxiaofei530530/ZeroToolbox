/**
 * ZeroToolbox authorization and update-manifest service.
 *
 * Runs entirely inside Cloudflare Workers Free with D1 Free.
 * No custom domain or route is configured here: only the automatically assigned
 * workers.dev hostname serves this Worker.
 */

export interface Env {
  DB: D1Database;
  ADMIN_TOKEN: string;
  CARD_HASH_PEPPER: string;
  TOKEN_HASH_PEPPER: string;
  RELEASE_PUBLIC_KEY_SPKI_B64: string;
  RELEASE_URL_PREFIX: string;
  RELEASE_PLATFORM: string;
}

const encoder = new TextEncoder();
const decoder = new TextDecoder();
const MAX_BODY_BYTES = 64 * 1024;
const MAX_CARD_COUNT = 500;
const MAX_DURATION_SECONDS = 100 * 365 * 24 * 60 * 60;
const SEMVER_RE = /^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$/;
const INSTALL_ID_RE = /^[A-Za-z0-9][A-Za-z0-9_-]{15,95}$/;
const HEX64_RE = /^[0-9a-f]{64}$/;

class ApiError extends Error {
  constructor(
    readonly status: number,
    readonly code: string,
    message: string,
  ) {
    super(message);
  }
}

function json(data: unknown, status = 200, extraHeaders: Record<string, string> = {}): Response {
  return new Response(JSON.stringify(data), {
    status,
    headers: {
      "content-type": "application/json; charset=utf-8",
      "cache-control": "no-store",
      "x-content-type-options": "nosniff",
      ...extraHeaders,
    },
  });
}

function iso(ms: number): string {
  return new Date(ms).toISOString();
}

function bytesToHex(bytes: Uint8Array): string {
  let out = "";
  for (const b of bytes) out += b.toString(16).padStart(2, "0");
  return out;
}

function bytesToBase64(bytes: Uint8Array): string {
  let binary = "";
  for (const b of bytes) binary += String.fromCharCode(b);
  return btoa(binary);
}

function base64ToBytes(text: string): Uint8Array {
  if (!/^[A-Za-z0-9+/]+={0,2}$/.test(text)) throw new Error("invalid base64");
  const binary = atob(text);
  const out = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i++) out[i] = binary.charCodeAt(i);
  return out;
}

function base64Url(bytes: Uint8Array): string {
  return bytesToBase64(bytes).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/g, "");
}

function randomBytes(length: number): Uint8Array {
  const out = new Uint8Array(length);
  crypto.getRandomValues(out);
  return out;
}

async function hmacHex(secret: string, value: string): Promise<string> {
  const key = await crypto.subtle.importKey(
    "raw",
    encoder.encode(secret),
    { name: "HMAC", hash: "SHA-256" },
    false,
    ["sign"],
  );
  return bytesToHex(new Uint8Array(await crypto.subtle.sign("HMAC", key, encoder.encode(value))));
}

async function sha256Hex(value: string): Promise<string> {
  return bytesToHex(new Uint8Array(await crypto.subtle.digest("SHA-256", encoder.encode(value))));
}

/** Compare two strings without returning at the first differing byte. */
async function secureEqual(a: string, b: string): Promise<boolean> {
  const [ha, hb] = await Promise.all([sha256Hex(a), sha256Hex(b)]);
  let diff = 0;
  for (let i = 0; i < ha.length; i++) diff |= ha.charCodeAt(i) ^ hb.charCodeAt(i);
  return diff === 0;
}

function requireString(value: unknown, name: string, maxLength: number): string {
  if (typeof value !== "string" || value.length === 0 || value.length > maxLength) {
    throw new ApiError(400, "invalid_request", `${name} is invalid`);
  }
  return value;
}

function bearer(request: Request): string {
  const header = request.headers.get("authorization") ?? "";
  if (!header.startsWith("Bearer ")) return "";
  return header.slice(7).trim();
}

async function requireAdmin(request: Request, env: Env): Promise<void> {
  const supplied = bearer(request);
  if (!supplied || !env.ADMIN_TOKEN || !(await secureEqual(supplied, env.ADMIN_TOKEN))) {
    throw new ApiError(401, "unauthorized", "Administrator credential is missing or invalid.");
  }
}

async function readJson(request: Request): Promise<Record<string, unknown>> {
  if (request.method !== "POST") throw new ApiError(405, "method_not_allowed", "Use POST.");
  const declared = Number(request.headers.get("content-length") ?? "0");
  if (Number.isFinite(declared) && declared > MAX_BODY_BYTES) {
    throw new ApiError(413, "payload_too_large", "Request body is too large.");
  }
  let raw: string;
  try {
    raw = await request.text();
  } catch {
    throw new ApiError(400, "invalid_json", "Request body could not be read.");
  }
  if (encoder.encode(raw).byteLength > MAX_BODY_BYTES) {
    throw new ApiError(413, "payload_too_large", "Request body is too large.");
  }
  let parsed: unknown;
  try {
    parsed = JSON.parse(raw);
  } catch {
    throw new ApiError(400, "invalid_json", "Request body must be valid JSON.");
  }
  if (typeof parsed !== "object" || parsed === null || Array.isArray(parsed)) {
    throw new ApiError(400, "invalid_json", "Request body must be a JSON object.");
  }
  return parsed as Record<string, unknown>;
}

function parseSemver(value: string): [number, number, number] {
  const match = SEMVER_RE.exec(value);
  if (!match) throw new Error("invalid semantic version");
  const parts = [Number(match[1]), Number(match[2]), Number(match[3])] as [number, number, number];
  if (!parts.every(Number.isSafeInteger)) throw new Error("semantic version component is too large");
  return parts;
}

function compareSemver(a: string, b: string): number {
  const pa = parseSemver(a);
  const pb = parseSemver(b);
  for (let i = 0; i < 3; i++) {
    if (pa[i] !== pb[i]) return pa[i] < pb[i] ? -1 : 1;
  }
  return 0;
}

async function audit(
  env: Env,
  event: string,
  licenseId: string | null = null,
  detail: string | null = null,
): Promise<void> {
  try {
    await env.DB.prepare("INSERT INTO audit_events (ts, event, license_id, detail) VALUES (?1, ?2, ?3, ?4)")
      .bind(Date.now(), event, licenseId, detail)
      .run();
  } catch {
    // An audit insertion failure must not invalidate a license already committed.
  }
}

// ---------------------------------------------------------------------------
// Device authorization
// ---------------------------------------------------------------------------

async function activate(request: Request, env: Env): Promise<Response> {
  const body = await readJson(request);
  const rawCard = requireString(body.card_code, "card_code", 128).trim().toUpperCase();
  const installId = requireString(body.install_id, "install_id", 96);
  if (!INSTALL_ID_RE.test(installId)) throw new ApiError(400, "invalid_install_id", "install_id format is invalid.");
  const appVersion = typeof body.app_version === "string" ? body.app_version.slice(0, 32) : null;
  const now = Date.now();
  const codeHash = await hmacHex(env.CARD_HASH_PEPPER, rawCard);
  const row = await env.DB.prepare(
    "SELECT id, status, install_id, activated_at, expires_at, duration_seconds, is_permanent FROM licenses WHERE code_hash = ?1",
  )
    .bind(codeHash)
    .first<{
      id: string;
      status: string;
      install_id: string | null;
      activated_at: number | null;
      expires_at: number | null;
      duration_seconds: number;
      is_permanent: number;
    }>();

  if (!row) {
    await audit(env, "activate_rejected", null, "invalid_card");
    throw new ApiError(401, "invalid_card", "Card code is invalid.");
  }
  if (row.status === "revoked") {
    await audit(env, "activate_rejected", row.id, "revoked");
    throw new ApiError(403, "license_revoked", "This card has been revoked.");
  }
  if (row.install_id !== null || row.status === "bound") {
    await audit(env, "activate_rejected", row.id, "already_bound");
    throw new ApiError(409, "already_bound", "This card is already bound to a device.");
  }
  const isPermanent = row.is_permanent === 1;
  // A new finite card has no expiry until its first activation. A previously
  // bound or unbound card already carries that timestamp and must still expire.
  // Perpetual rows never consult expires_at, including any stale placeholder.
  if (!isPermanent && row.expires_at !== null && now >= row.expires_at) {
    await audit(env, "activate_rejected", row.id, "expired");
    throw new ApiError(403, "license_expired", "This card has expired.");
  }

  const token = base64Url(randomBytes(32));
  const tokenHash = await hmacHex(env.TOKEN_HASH_PEPPER, token);
  const activatedAt = row.activated_at ?? now;
  const expiresAt = isPermanent ? null : (row.expires_at ?? now + row.duration_seconds * 1000);

  // The WHERE clause is part of the compare-and-set: concurrent activations race
  // on one UPDATE and only the request that changes the row receives a token.
  const updated = await env.DB.prepare(
    `UPDATE licenses
        SET install_id = ?1, token_hash = ?2, status = 'bound',
            activated_at = ?3, expires_at = ?4, last_seen_at = ?5
      WHERE id = ?6 AND install_id IS NULL AND status IN ('unused', 'unbound')`,
  )
    .bind(installId, tokenHash, activatedAt, expiresAt, now, row.id)
    .run();
  if ((updated.meta.changes ?? 0) !== 1) {
    throw new ApiError(409, "already_bound", "This card is already bound to a device.");
  }
  await audit(env, "activated", row.id, appVersion ? `version=${appVersion}` : null);
  return json({
    ok: true,
    license_id: row.id,
    token,
    activated_at: iso(activatedAt),
    expires_at: expiresAt === null ? null : iso(expiresAt),
    permanent: isPermanent,
    server_time: iso(now),
  });
}

interface DeviceRow {
  id: string;
  status: string;
  install_id: string | null;
  token_hash: string | null;
  activated_at: number | null;
  expires_at: number | null;
  is_permanent: number;
}

async function authenticateDevice(request: Request, env: Env, installId: string): Promise<DeviceRow> {
  const token = bearer(request);
  if (!token || token.length > 256) throw new ApiError(401, "invalid_token", "Device token is missing or invalid.");
  if (!INSTALL_ID_RE.test(installId)) throw new ApiError(400, "invalid_install_id", "install_id format is invalid.");
  const tokenHash = await hmacHex(env.TOKEN_HASH_PEPPER, token);
  const row = await env.DB.prepare(
    "SELECT id, status, install_id, token_hash, activated_at, expires_at, is_permanent FROM licenses WHERE token_hash = ?1",
  )
    .bind(tokenHash)
    .first<DeviceRow>();
  if (!row) throw new ApiError(401, "invalid_token", "Device token is missing or invalid.");
  if (row.status === "revoked") throw new ApiError(403, "license_revoked", "This license has been revoked.");
  if (row.status !== "bound" || row.install_id !== installId) {
    throw new ApiError(403, "device_mismatch", "This license is bound to a different device.");
  }
  if (row.is_permanent !== 1 && (row.expires_at === null || Date.now() >= row.expires_at)) {
    throw new ApiError(403, "license_expired", "This license has expired.");
  }
  return row;
}

async function check(request: Request, env: Env): Promise<Response> {
  const body = await readJson(request);
  const installId = requireString(body.install_id, "install_id", 96);
  const row = await authenticateDevice(request, env, installId);
  const now = Date.now();
  const isPermanent = row.is_permanent === 1;
  await env.DB.prepare("UPDATE licenses SET last_seen_at = ?1 WHERE id = ?2").bind(now, row.id).run();
  return json({
    ok: true,
    valid: true,
    license_id: row.id,
    activated_at: iso(row.activated_at!),
    expires_at: isPermanent ? null : iso(row.expires_at!),
    permanent: isPermanent,
    server_time: iso(now),
  });
}

// ---------------------------------------------------------------------------
// Signed update manifests
// ---------------------------------------------------------------------------

interface ReleaseManifest {
  version: string;
  platform: string;
  url: string;
  size: number;
  sha256: string;
  min_version: string;
  mandatory: boolean;
  published_at: string;
  key_id: string;
}

/**
 * Domain-separated, line-oriented canonical bytes shared verbatim with the C#
 * signer/client. No field can contain a newline.
 */
function canonicalManifest(m: ReleaseManifest): string {
  return [
    "ZT-MANIFEST-V1",
    m.version,
    m.platform,
    m.url,
    String(m.size),
    m.sha256,
    m.min_version,
    m.mandatory ? "true" : "false",
    m.published_at,
    m.key_id,
  ].join("\n");
}

function parseManifest(
  value: unknown,
  approved: { prefix: string; keyId: string; platform: string },
): ReleaseManifest {
  if (typeof value !== "object" || value === null || Array.isArray(value)) {
    throw new ApiError(400, "invalid_manifest", "manifest must be an object.");
  }
  const v = value as Record<string, unknown>;
  const keys = [
    "version", "platform", "url", "size", "sha256", "min_version",
    "mandatory", "published_at", "key_id",
  ];
  if (Object.keys(v).length !== keys.length || keys.some((k) => !(k in v))) {
    throw new ApiError(400, "invalid_manifest", "manifest fields are incomplete or unexpected.");
  }
  const version = requireString(v.version, "version", 32);
  const platform = requireString(v.platform, "platform", 32);
  const url = requireString(v.url, "url", 1024);
  const sha256 = requireString(v.sha256, "sha256", 64).toLowerCase();
  const minVersion = requireString(v.min_version, "min_version", 32);
  const publishedAt = requireString(v.published_at, "published_at", 40);
  const keyId = requireString(v.key_id, "key_id", 64);
  if (typeof v.size !== "number" || !Number.isSafeInteger(v.size) || v.size <= 0 || v.size > 8 * 1024 * 1024 * 1024) {
    throw new ApiError(400, "invalid_manifest", "size is invalid.");
  }
  if (typeof v.mandatory !== "boolean") throw new ApiError(400, "invalid_manifest", "mandatory must be a boolean.");
  try {
    parseSemver(version);
    parseSemver(minVersion);
  } catch {
    throw new ApiError(400, "invalid_manifest", "version fields must use major.minor.patch.");
  }
  if (compareSemver(version, minVersion) < 0) {
    throw new ApiError(400, "invalid_manifest", "version cannot be older than min_version.");
  }
  if (!HEX64_RE.test(sha256)) throw new ApiError(400, "invalid_manifest", "sha256 must be 64 lowercase hex characters.");
  if (Number.isNaN(Date.parse(publishedAt)) || new Date(publishedAt).toISOString() !== publishedAt) {
    throw new ApiError(400, "invalid_manifest", "published_at must be a canonical UTC ISO-8601 timestamp.");
  }
  if (!/^[0-9a-f]{16,64}$/.test(keyId)) throw new ApiError(400, "invalid_manifest", "key_id is invalid.");
  if (!url.startsWith(approved.prefix) || /\s/.test(url)) {
    throw new ApiError(400, "invalid_manifest_url", "Manifest URL is outside the approved release prefix.");
  }
  if (keyId !== approved.keyId) {
    throw new ApiError(400, "invalid_key_id", "Manifest key_id does not match the pinned signing key.");
  }
  if (platform !== approved.platform) {
    throw new ApiError(400, "invalid_platform", "Manifest platform is not enabled on this server.");
  }
  return { version, platform, url, size: v.size, sha256, min_version: minVersion, mandatory: v.mandatory, published_at: publishedAt, key_id: keyId };
}

async function registerRelease(request: Request, env: Env): Promise<Response> {
  await requireAdmin(request, env);
  const pubDer = base64ToBytes(env.RELEASE_PUBLIC_KEY_SPKI_B64);
  const approved = {
    prefix: env.RELEASE_URL_PREFIX,
    platform: env.RELEASE_PLATFORM,
    keyId: bytesToHex(new Uint8Array(await crypto.subtle.digest("SHA-256", pubDer))).slice(0, 16),
  };

  const body = await readJson(request);
  const manifest = parseManifest(body.manifest, approved);
  const signatureText = requireString(body.signature, "signature", 256);
  let signature: Uint8Array;
  try {
    signature = base64ToBytes(signatureText);
  } catch {
    throw new ApiError(400, "invalid_signature", "Signature is not valid base64.");
  }
  if (signature.length !== 64) throw new ApiError(400, "invalid_signature", "ECDSA P-256 signature must be 64 bytes.");
  let verified = false;
  try {
    const key = await crypto.subtle.importKey(
      "spki", pubDer, { name: "ECDSA", namedCurve: "P-256" }, false, ["verify"],
    );
    verified = await crypto.subtle.verify(
      { name: "ECDSA", hash: "SHA-256" }, key, signature, encoder.encode(canonicalManifest(manifest)),
    );
  } catch {
    verified = false;
  }
  if (!verified) throw new ApiError(400, "invalid_signature", "Manifest signature verification failed.");

  const [major, minor, patch] = parseSemver(manifest.version);
  const existing = await env.DB.prepare("SELECT id FROM releases WHERE platform = ?1 AND version = ?2")
    .bind(manifest.platform, manifest.version)
    .first<{ id: number }>();
  if (existing) throw new ApiError(409, "release_exists", "That version is already registered.");
  const now = Date.now();
  const manifestJson = JSON.stringify(manifest);
  try {
    await env.DB.prepare(
      `INSERT INTO releases
        (platform, version, major, minor, patch, url, size, sha256, min_version, mandatory,
         published_at, key_id, signature, manifest_json, status, created_at)
       VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11, ?12, ?13, ?14, 'active', ?15)`,
    )
      .bind(
        manifest.platform, manifest.version, major, minor, patch, manifest.url, manifest.size,
        manifest.sha256, manifest.min_version, manifest.mandatory ? 1 : 0, manifest.published_at,
        manifest.key_id, signatureText, manifestJson, now,
      )
      .run();
  } catch {
    throw new ApiError(409, "release_exists", "That version could not be registered because it already exists.");
  }
  await audit(env, "release_registered", null, `${manifest.platform}/${manifest.version}`);
  return json({ ok: true, release: manifest, status: "active", registered_at: iso(now) }, 201);
}

async function withdrawRelease(request: Request, env: Env): Promise<Response> {
  await requireAdmin(request, env);
  const body = await readJson(request);
  const version = requireString(body.version, "version", 32);
  const platform = typeof body.platform === "string" ? body.platform : env.RELEASE_PLATFORM;
  try { parseSemver(version); } catch { throw new ApiError(400, "invalid_version", "version is invalid."); }
  const now = Date.now();
  const result = await env.DB.prepare(
    "UPDATE releases SET status = 'withdrawn', withdrawn_at = ?1 WHERE platform = ?2 AND version = ?3 AND status = 'active'",
  )
    .bind(now, platform, version)
    .run();
  if ((result.meta.changes ?? 0) !== 1) {
    throw new ApiError(404, "release_not_found_or_withdrawn", "No active release exists for that version.");
  }
  await audit(env, "release_withdrawn", null, `${platform}/${version}`);
  return json({ ok: true, version, platform, status: "withdrawn", withdrawn_at: iso(now) });
}

async function update(request: Request, env: Env): Promise<Response> {
  const body = await readJson(request);
  const installId = requireString(body.install_id, "install_id", 96);
  const currentVersion = requireString(body.current_version, "current_version", 32);
  const platform = typeof body.platform === "string" ? body.platform : env.RELEASE_PLATFORM;
  try { parseSemver(currentVersion); } catch { throw new ApiError(400, "invalid_version", "current_version is invalid."); }
  if (platform !== env.RELEASE_PLATFORM) throw new ApiError(400, "unsupported_platform", "No releases exist for this platform.");
  await authenticateDevice(request, env, installId);
  const now = Date.now();
  const row = await env.DB.prepare(
    `SELECT version, manifest_json, signature, min_version, mandatory
       FROM releases
      WHERE platform = ?1 AND status = 'active'
      ORDER BY major DESC, minor DESC, patch DESC, id DESC
      LIMIT 1`,
  )
    .bind(platform)
    .first<{ version: string; manifest_json: string; signature: string; min_version: string; mandatory: number }>();
  if (!row || compareSemver(row.version, currentVersion) <= 0) {
    return json({ ok: true, update_available: false, current_version: currentVersion, server_time: iso(now) });
  }
  const manifest = JSON.parse(row.manifest_json) as ReleaseManifest;
  // min_version is signed. A client older than the supported floor is forced to
  // take the newest signed release even when that release is optional for others.
  const effectiveMandatory = row.mandatory === 1 || compareSemver(currentVersion, row.min_version) < 0;
  return json({
    ok: true,
    update_available: true,
    current_version: currentVersion,
    mandatory: effectiveMandatory,
    min_version: row.min_version,
    manifest,
    signature: row.signature,
    server_time: iso(now),
  });
}

// ---------------------------------------------------------------------------
// Administrator endpoints
// ---------------------------------------------------------------------------

async function generateCards(request: Request, env: Env): Promise<Response> {
  await requireAdmin(request, env);
  const body = await readJson(request);
  const countRaw = body.count ?? 1;
  if (typeof countRaw !== "number" || !Number.isInteger(countRaw) || countRaw < 1 || countRaw > MAX_CARD_COUNT) {
    throw new ApiError(400, "invalid_count", `count must be an integer from 1 to ${MAX_CARD_COUNT}.`);
  }
  if (body.permanent !== undefined && typeof body.permanent !== "boolean") {
    throw new ApiError(400, "invalid_permanent", "permanent must be a boolean.");
  }
  const permanent = body.permanent === true;
  let durationSeconds: number | null = null;
  if (permanent) {
    if (body.duration_days !== undefined || body.duration_seconds !== undefined) {
      throw new ApiError(400, "invalid_duration", "Perpetual cards cannot include a finite duration.");
    }
  } else if (body.duration_days !== undefined) {
    if (typeof body.duration_days !== "number" || !Number.isInteger(body.duration_days) || body.duration_days < 1 || body.duration_days > 36500) {
      throw new ApiError(400, "invalid_duration", "duration_days must be an integer from 1 to 36500.");
    }
    if (body.duration_seconds !== undefined) throw new ApiError(400, "invalid_duration", "Provide only one duration field.");
    durationSeconds = body.duration_days * 86400;
  } else if (body.duration_seconds !== undefined) {
    if (typeof body.duration_seconds !== "number" || !Number.isInteger(body.duration_seconds) || body.duration_seconds < 1 || body.duration_seconds > MAX_DURATION_SECONDS) {
      throw new ApiError(400, "invalid_duration", "duration_seconds must be a positive integer.");
    }
    durationSeconds = body.duration_seconds;
  } else {
    throw new ApiError(400, "invalid_duration", "Provide duration_days (or duration_seconds for controlled tests).");
  }
  if (durationSeconds !== null && durationSeconds > MAX_DURATION_SECONDS) throw new ApiError(400, "invalid_duration", "Duration is too large.");

  const now = Date.now();
  const cards: Array<{ id: string; code: string; duration_seconds: number | null; permanent: boolean }> = [];
  const statements: D1PreparedStatement[] = [];
  for (let i = 0; i < countRaw; i++) {
    const id = crypto.randomUUID();
    const hex = bytesToHex(randomBytes(16)).toUpperCase();
    const groups = hex.match(/.{1,4}/g)!;
    const code = `ZT-${groups.join("-")}`;
    const hash = await hmacHex(env.CARD_HASH_PEPPER, code);
    cards.push({ id, code, duration_seconds: durationSeconds, permanent });
    statements.push(
      env.DB.prepare(
        "INSERT INTO licenses (id, code_hash, duration_seconds, status, created_at, is_permanent) VALUES (?1, ?2, ?3, 'unused', ?4, ?5)",
      ).bind(id, hash, durationSeconds ?? 1, now, permanent ? 1 : 0),
    );
    if (statements.length === 50) {
      await env.DB.batch(statements.splice(0));
    }
  }
  if (statements.length) await env.DB.batch(statements);
  await audit(
    env, "cards_generated", null,
    `count=${countRaw};${permanent ? "permanent=true" : `duration_seconds=${durationSeconds}`}`,
  );
  return json({
    ok: true,
    cards,
    duration_seconds: durationSeconds,
    permanent,
    policy: permanent
      ? "Perpetual licenses have no expiry. Revocation and device binding still apply."
      : "Expiry is computed from the first successful activation using server UTC time.",
    notice: "Plaintext card codes are returned only in this response. The database stores only HMAC hashes.",
    server_time: iso(now),
  }, 201);
}

async function listLicenses(request: Request, env: Env): Promise<Response> {
  await requireAdmin(request, env);
  const url = new URL(request.url);
  const limitRaw = Number(url.searchParams.get("limit") ?? "100");
  const limit = Number.isInteger(limitRaw) && limitRaw > 0 ? Math.min(limitRaw, 500) : 100;
  const rows = await env.DB.prepare(
    `SELECT id, duration_seconds, is_permanent, status, install_id IS NOT NULL AS bound, activated_at, expires_at,
            created_at, last_seen_at, revoked_at, unbind_count
       FROM licenses ORDER BY created_at DESC LIMIT ?1`,
  )
    .bind(limit)
    .all();
  const licenses = (rows.results ?? []).map((row) => {
    const value = row as Record<string, unknown>;
    const isPermanent = value.is_permanent === 1;
    return { ...value, is_permanent: isPermanent, permanent: isPermanent };
  });
  return json({ ok: true, licenses, server_time: iso(Date.now()) });
}

function optionalInstallId(value: unknown): string | null {
  if (value === undefined || value === null || value === "") return null;
  return requireString(value, "install_id", 96);
}

async function unbind(request: Request, env: Env): Promise<Response> {
  await requireAdmin(request, env);
  const body = await readJson(request);
  const licenseId = requireString(body.license_id, "license_id", 64);
  optionalInstallId(body.install_id);
  const row = await env.DB.prepare("SELECT id, status, activated_at FROM licenses WHERE id = ?1")
    .bind(licenseId)
    .first<{ id: string; status: string; activated_at: number | null }>();
  if (!row) throw new ApiError(404, "license_not_found", "License was not found.");
  if (row.status === "revoked") throw new ApiError(409, "license_revoked", "Revoked licenses cannot be unbound.");
  const now = Date.now();
  if (row.status === "unused" || (row.status === "unbound" && row.activated_at === null)) {
    return json({ ok: true, license_id: row.id, status: "unused", changed: false, server_time: iso(now) });
  }
  const nextStatus = row.activated_at === null ? "unused" : "unbound";
  await env.DB.prepare(
    `UPDATE licenses
        SET install_id = NULL, token_hash = NULL, status = ?1, unbind_count = unbind_count + 1
      WHERE id = ?2 AND status != 'revoked'`,
  )
    .bind(nextStatus, row.id)
    .run();
  await audit(env, "unbound", row.id, "expiry_preserved=true");
  return json({
    ok: true,
    license_id: row.id,
    status: nextStatus,
    changed: true,
    expiry_preserved: row.activated_at !== null,
    server_time: iso(now),
  });
}

async function revoke(request: Request, env: Env): Promise<Response> {
  await requireAdmin(request, env);
  const body = await readJson(request);
  const licenseId = requireString(body.license_id, "license_id", 64);
  const now = Date.now();
  const result = await env.DB.prepare(
    "UPDATE licenses SET status = 'revoked', revoked_at = ?1 WHERE id = ?2 AND status != 'revoked'",
  )
    .bind(now, licenseId)
    .run();
  if ((result.meta.changes ?? 0) === 1) {
    await audit(env, "revoked", licenseId, null);
    return json({ ok: true, license_id: licenseId, status: "revoked", changed: true, server_time: iso(now) });
  }
  const existing = await env.DB.prepare("SELECT status FROM licenses WHERE id = ?1").bind(licenseId).first<{ status: string }>();
  if (!existing) throw new ApiError(404, "license_not_found", "License was not found.");
  return json({ ok: true, license_id: licenseId, status: "revoked", changed: false, server_time: iso(now) });
}

// ---------------------------------------------------------------------------
// HTTP entry point
// ---------------------------------------------------------------------------

export default {
  async fetch(request: Request, env: Env): Promise<Response> {
    const url = new URL(request.url);
    try {
      if (request.method === "GET" && url.pathname === "/api/health") {
        return json({ ok: true, service: "zero-toolbox-auth", server_time: iso(Date.now()) });
      }
      if (request.method === "POST" && url.pathname === "/api/activate") return await activate(request, env);
      if (request.method === "POST" && url.pathname === "/api/check") return await check(request, env);
      if (request.method === "POST" && url.pathname === "/api/update") return await update(request, env);
      if (request.method === "POST" && url.pathname === "/api/admin/cards") return await generateCards(request, env);
      if (request.method === "GET" && url.pathname === "/api/admin/licenses") {
        await requireAdmin(request, env);
        return await listLicenses(request, env);
      }
      if (request.method === "POST" && url.pathname === "/api/admin/unbind") return await unbind(request, env);
      if (request.method === "POST" && url.pathname === "/api/admin/revoke") return await revoke(request, env);
      if (request.method === "POST" && url.pathname === "/api/admin/releases/register") return await registerRelease(request, env);
      if (request.method === "POST" && url.pathname === "/api/admin/releases/withdraw") return await withdrawRelease(request, env);
      throw new ApiError(404, "not_found", "Endpoint does not exist.");
    } catch (error) {
      if (error instanceof ApiError) {
        return json({ ok: false, error: { code: error.code, message: error.message }, server_time: iso(Date.now()) }, error.status);
      }
      // Do not log request bodies, tokens, or card codes.
      return json({ ok: false, error: { code: "internal_error", message: "Unexpected server error." }, server_time: iso(Date.now()) }, 500);
    }
  },
} satisfies ExportedHandler<Env>;
