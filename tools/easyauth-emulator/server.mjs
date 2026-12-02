import http from "node:http";
import https from "node:https";
import { URL } from "node:url";

const PORT = Number.parseInt(process.env.PORT ?? "8080", 10);
const UPSTREAM_URL = new URL(process.env.UPSTREAM_URL ?? "http://host.docker.internal:7072");
const ALLOWED_TENANT_ID = process.env.ALLOWED_TENANT_ID ?? "00000000-0000-0000-0000-000000000001";
const OPERATOR_ROLE = process.env.OPERATOR_ROLE ?? "Edc.Admin.Operator";
const UNAUTHENTICATED_ACTION = (process.env.UNAUTHENTICATED_ACTION ?? "AllowAnonymous").trim();

const SESSION_COOKIE_NAME = "AppServiceAuthSession";
const MAX_FORM_BODY_BYTES = 64 * 1024;

const STRIPPED_HEADERS = new Set([
  "x-ms-client-principal",
  "x-ms-client-principal-name",
  "x-ms-client-principal-id",
  "x-ms-client-principal-idp",
  "x-ms-token-aad-id-token",
  "x-ms-token-aad-access-token",
  "x-ms-token-aad-refresh-token",
  "x-ms-token-aad-expires-on",
]);

const PRESET_PERSONAS = {
  operator: {
    label: "DfE Admin Operator (Authorised)",
    description: `Valid tenant (${ALLOWED_TENANT_ID}) with ${OPERATOR_ROLE} role.`,
    oid: "11111111-1111-1111-1111-111111111111",
    tid: ALLOWED_TENANT_ID,
    name: "Business Operator",
    email: "business.operator@education.gov.uk",
    roles: [OPERATOR_ROLE],
    groups: [],
  },
  norole: {
    label: "Signed-in User — Missing Role (403)",
    description: `Valid tenant (${ALLOWED_TENANT_ID}) with no assigned EDC roles.`,
    oid: "22222222-2222-2222-2222-222222222222",
    tid: ALLOWED_TENANT_ID,
    name: "Bob Standard",
    email: "Bob.standard@education.gov.uk",
    roles: [],
    groups: [],
  },
  wrongtenant: {
    label: "External Tenant User (403)",
    description: "Unauthorised tenant (99999999-9999-9999-9999-999999999999) even with Operator role.",
    oid: "33333333-3333-3333-3333-333333333333",
    tid: "99999999-9999-9999-9999-999999999999",
    name: "Surveyor External",
    email: "surveyor.external@other-org.example",
    roles: [OPERATOR_ROLE],
    groups: [],
  },
};

function escapeHtml(value) {
  return String(value ?? "")
    .replaceAll("&", "&amp;")
    .replaceAll("<", "&lt;")
    .replaceAll(">", "&gt;")
    .replaceAll('"', "&quot;")
    .replaceAll("'", "&#39;");
}

function sanitiseLocalRedirect(rawUrl, fallback) {
  if (!rawUrl || typeof rawUrl !== "string") {
    return fallback;
  }

  const trimmed = rawUrl.trim();
  if (!trimmed.startsWith("/") || trimmed.startsWith("//") || trimmed.startsWith("/\\") || /[\r\n]/.test(trimmed)) {
    return fallback;
  }

  try {
    const decoded = decodeURIComponent(trimmed);
    if (!decoded.startsWith("/") || decoded.startsWith("//") || decoded.startsWith("/\\") || /[\r\n]/.test(decoded)) {
      return fallback;
    }
  } catch {
    return fallback;
  }

  return trimmed;
}

function parseCookies(cookieHeader) {
  const cookies = {};
  if (!cookieHeader) {
    return cookies;
  }

  for (const part of cookieHeader.split(";")) {
    const eqIndex = part.indexOf("=");
    if (eqIndex <= 0) {
      continue;
    }

    const name = part.slice(0, eqIndex).trim();
    const val = part.slice(eqIndex + 1).trim();
    if (name) {
      cookies[name] = val;
    }
  }

  return cookies;
}

function buildClientPrincipal({ oid, tid, name, email, roles, groups }) {
  const claims = [];

  if (oid) {
    claims.push({ typ: "oid", val: oid });
    claims.push({ typ: "http://schemas.microsoft.com/identity/claims/objectidentifier", val: oid });
  }
  if (tid) {
    claims.push({ typ: "tid", val: tid });
    claims.push({ typ: "http://schemas.microsoft.com/identity/claims/tenantid", val: tid });
  }
  if (name) {
    claims.push({ typ: "name", val: name });
  }
  if (email) {
    claims.push({ typ: "preferred_username", val: email });
    claims.push({ typ: "email", val: email });
  }

  for (const role of roles ?? []) {
    if (role) {
      claims.push({ typ: "roles", val: role });
    }
  }

  for (const group of groups ?? []) {
    if (group) {
      claims.push({ typ: "groups", val: group });
    }
  }

  return {
    auth_typ: "aad",
    name_typ: "name",
    role_typ: "roles",
    claims,
  };
}

function encodePrincipalToCookie(principal) {
  return Buffer.from(JSON.stringify(principal), "utf8").toString("base64url");
}

function decodePrincipalFromCookie(cookieValue) {
  if (!cookieValue) {
    return null;
  }

  try {
    const json = Buffer.from(cookieValue, "base64url").toString("utf8");
    const parsed = JSON.parse(json);
    if (!parsed || !Array.isArray(parsed.claims) || parsed.claims.length === 0) {
      return null;
    }

    return {
      principal: parsed,
      base64Standard: Buffer.from(json, "utf8").toString("base64"),
    };
  } catch {
    return null;
  }
}

function findClaim(principal, types) {
  for (const type of types) {
    const match = principal.claims.find(
      (c) => typeof c?.typ === "string" && c.typ.toLowerCase() === type.toLowerCase() && c.val,
    );
    if (match) {
      return match.val;
    }
  }
  return "";
}

function readFormBody(req) {
  return new Promise((resolve, reject) => {
    const chunks = [];
    let totalBytes = 0;

    req.on("data", (chunk) => {
      totalBytes += chunk.length;
      if (totalBytes > MAX_FORM_BODY_BYTES) {
        reject(new Error("Form body too large"));
        req.destroy();
        return;
      }
      chunks.push(chunk);
    });

    req.on("end", () => {
      const raw = Buffer.concat(chunks).toString("utf8");
      resolve(new URLSearchParams(raw));
    });

    req.on("error", reject);
  });
}

function splitList(raw) {
  return String(raw ?? "")
    .split(/[,;\n]/)
    .map((item) => item.trim())
    .filter(Boolean);
}

function renderLoginPage(redirectUri, activeSession) {
  const currentUser = activeSession
    ? findClaim(activeSession.principal, ["preferred_username", "name"])
    : null;

  const presetCards = Object.entries(PRESET_PERSONAS)
    .map(
      ([key, persona]) => `
        <form method="post" action="/.auth/login/aad" class="persona-card">
          <input type="hidden" name="persona" value="${escapeHtml(key)}" />
          <input type="hidden" name="post_login_redirect_uri" value="${escapeHtml(redirectUri)}" />
          <div class="persona-info">
            <div class="persona-title">${escapeHtml(persona.label)}</div>
            <div class="persona-desc">${escapeHtml(persona.description)}</div>
            <div class="persona-meta"><code>${escapeHtml(persona.email)}</code></div>
          </div>
          <button type="submit" class="btn">Sign in</button>
        </form>`,
    )
    .join("\n");

  return `<!DOCTYPE html>
<html lang="en">
<head>
  <meta charset="utf-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1" />
  <title>Local Entra ID / Easy Auth Emulator — EDC Admin</title>
  <style>
    :root { --dfe-blue: #003a69; --gov-green: #00703c; --gov-green-hover: #005a30; --border: #b1b4b6; --bg: #f3f2f1; }
    * { box-sizing: border-box; }
    body { margin: 0; font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, Arial, sans-serif; background: var(--bg); color: #0b0c0c; line-height: 1.45; }
    header { background: var(--dfe-blue); color: #fff; padding: 16px 24px; border-bottom: 4px solid #347ca9; }
    header h1 { margin: 0; font-size: 20px; font-weight: 700; }
    header p { margin: 4px 0 0; font-size: 13px; opacity: 0.9; }
    main { max-width: 760px; margin: 32px auto; padding: 0 20px 48px; }
    .banner { background: #fff; border-left: 5px solid #1d70b8; padding: 14px 16px; margin-bottom: 24px; font-size: 14px; }
    .banner code { background: #f3f2f1; padding: 2px 5px; }
    .section-title { font-size: 18px; margin: 24px 0 12px; }
    .persona-card { display: flex; align-items: center; justify-content: space-between; gap: 16px; background: #fff; border: 1px solid var(--border); padding: 16px; margin-bottom: 12px; }
    .persona-title { font-weight: 700; font-size: 16px; }
    .persona-desc { font-size: 14px; color: #505a5f; margin-top: 2px; }
    .persona-meta { font-size: 13px; margin-top: 6px; }
    .btn { background: var(--gov-green); color: #fff; border: none; padding: 10px 18px; font-size: 15px; font-weight: 600; cursor: pointer; white-space: nowrap; box-shadow: 0 2px 0 #002d18; }
    .btn:hover { background: var(--gov-green-hover); }
    .btn-secondary { background: #f3f2f1; color: #0b0c0c; box-shadow: 0 2px 0 #929191; text-decoration: none; display: inline-block; padding: 8px 14px; font-size: 14px; font-weight: 600; }
    details { background: #fff; border: 1px solid var(--border); padding: 16px; margin-top: 20px; }
    summary { cursor: pointer; font-weight: 700; font-size: 16px; }
    .field { margin-top: 12px; }
    .field label { display: block; font-size: 14px; font-weight: 600; margin-bottom: 4px; }
    .field input { width: 100%; padding: 8px 10px; font-size: 14px; border: 2px solid #0b0c0c; }
    .hint { font-size: 12px; color: #505a5f; margin-top: 2px; }
    .actions { margin-top: 16px; display: flex; gap: 12px; align-items: center; }
  </style>
</head>
<body>
  <header>
    <h1>Local Easy Auth / Entra ID Emulator</h1>
    <p>Proxying to <code>${escapeHtml(UPSTREAM_URL.origin)}</code> &bull; Unauthenticated action: <code>${escapeHtml(UNAUTHENTICATED_ACTION)}</code></p>
  </header>
  <main>
    <div class="banner">
      <strong>Local development only.</strong> Pick a test persona to set the <code>AppServiceAuthSession</code> cookie and inject <code>X-MS-CLIENT-PRINCIPAL</code> headers before redirecting to <code>${escapeHtml(redirectUri)}</code>.
      ${currentUser ? `<div style="margin-top:8px;">Currently signed in as <strong>${escapeHtml(currentUser)}</strong> &mdash; <a href="/.auth/logout">Sign out</a> &bull; <a href="/.auth/me">Inspect /.auth/me</a></div>` : ""}
    </div>

    <h2 class="section-title">Select a test persona</h2>
    ${presetCards}

    <details>
      <summary>Sign in with custom Entra ID claims (roles or Security Group GUIDs)</summary>
      <form method="post" action="/.auth/login/aad">
        <input type="hidden" name="persona" value="custom" />
        <input type="hidden" name="post_login_redirect_uri" value="${escapeHtml(redirectUri)}" />
        <div class="field">
          <label for="name">Display Name (<code>name</code>)</label>
          <input id="name" name="name" value="Custom Admin" required />
        </div>
        <div class="field">
          <label for="email">Email / UPN (<code>preferred_username</code>)</label>
          <input id="email" name="email" value="custom.admin@education.gov.uk" required />
        </div>
        <div class="field">
          <label for="oid">Object ID (<code>oid</code>)</label>
          <input id="oid" name="oid" value="44444444-4444-4444-4444-444444444444" required />
        </div>
        <div class="field">
          <label for="tid">Tenant ID (<code>tid</code>)</label>
          <input id="tid" name="tid" value="${escapeHtml(ALLOWED_TENANT_ID)}" required />
        </div>
        <div class="field">
          <label for="roles">App Roles (<code>roles</code>)</label>
          <input id="roles" name="roles" value="${escapeHtml(OPERATOR_ROLE)}" />
          <div class="hint">Comma- or semicolon-separated Entra App Role names.</div>
        </div>
        <div class="field">
          <label for="groups">Security Group GUIDs (<code>groups</code>)</label>
          <input id="groups" name="groups" value="" placeholder="e.g. 88888888-8888-8888-8888-888888888888" />
          <div class="hint">Optional comma- or semicolon-separated Entra Security Group GUIDs.</div>
        </div>
        <div class="actions">
          <button type="submit" class="btn">Sign in with custom claims</button>
        </div>
      </form>
    </details>
  </main>
</body>
</html>`;
}

async function handleAuthRoutes(req, res, requestUrl, session) {
  const pathname = requestUrl.pathname.replace(/\/+$/, "") || "/";

  if (pathname === "/.auth/login/aad" && req.method === "GET") {
    const redirectUri = sanitiseLocalRedirect(requestUrl.searchParams.get("post_login_redirect_uri"), "/manage");
    const html = renderLoginPage(redirectUri, session);
    res.writeHead(200, {
      "Content-Type": "text/html; charset=utf-8",
      "Cache-Control": "no-store",
    });
    res.end(html);
    return true;
  }

  if (pathname === "/.auth/login/aad" && req.method === "POST") {
    const form = await readFormBody(req);
    const redirectUri = sanitiseLocalRedirect(
      form.get("post_login_redirect_uri") ?? requestUrl.searchParams.get("post_login_redirect_uri"),
      "/manage",
    );

    const personaKey = (form.get("persona") ?? "operator").trim();
    let claimsInput;

    if (personaKey === "custom") {
      claimsInput = {
        oid: (form.get("oid") ?? "44444444-4444-4444-4444-444444444444").trim(),
        tid: (form.get("tid") ?? ALLOWED_TENANT_ID).trim(),
        name: (form.get("name") ?? "Custom Admin").trim(),
        email: (form.get("email") ?? "custom.admin@education.gov.uk").trim(),
        roles: splitList(form.get("roles")),
        groups: splitList(form.get("groups")),
      };
    } else {
      claimsInput = PRESET_PERSONAS[personaKey] ?? PRESET_PERSONAS.operator;
    }

    const principal = buildClientPrincipal(claimsInput);
    const cookieVal = encodePrincipalToCookie(principal);

    res.writeHead(302, {
      Location: redirectUri,
      "Set-Cookie": `${SESSION_COOKIE_NAME}=${cookieVal}; HttpOnly; SameSite=Lax; Path=/; Max-Age=28800`,
      "Cache-Control": "no-store",
    });
    res.end();
    return true;
  }

  if (pathname === "/.auth/logout") {
    const redirectUri = sanitiseLocalRedirect(
      requestUrl.searchParams.get("post_logout_redirect_uri"),
      "/manage/signed-out",
    );
    res.writeHead(302, {
      Location: redirectUri,
      "Set-Cookie": `${SESSION_COOKIE_NAME}=; HttpOnly; SameSite=Lax; Path=/; Max-Age=0; Expires=Thu, 01 Jan 1970 00:00:00 GMT`,
      "Cache-Control": "no-store",
    });
    res.end();
    return true;
  }

  if (pathname === "/.auth/me" && req.method === "GET") {
    const payload = session
      ? [
          {
            provider_name: "aad",
            user_id: findClaim(session.principal, ["preferred_username", "email", "name"]),
            user_claims: session.principal.claims,
          },
        ]
      : [];

    res.writeHead(200, {
      "Content-Type": "application/json; charset=utf-8",
      "Cache-Control": "no-store",
    });
    res.end(JSON.stringify(payload, null, 2));
    return true;
  }

  return false;
}

function proxyRequest(req, res, requestUrl, session) {
  if (!session && UNAUTHENTICATED_ACTION.toLowerCase() === "redirecttologinpage") {
    const returnUrl = encodeURIComponent(`${requestUrl.pathname}${requestUrl.search}`);
    res.writeHead(302, {
      Location: `/.auth/login/aad?post_login_redirect_uri=${returnUrl}`,
      "Cache-Control": "no-store",
    });
    res.end();
    return;
  }

  const forwardedHeaders = {};
  for (const [rawKey, value] of Object.entries(req.headers)) {
    const key = rawKey.toLowerCase();
    if (STRIPPED_HEADERS.has(key) || value === undefined) {
      continue;
    }
    forwardedHeaders[key] = value;
  }

  // Preserve the browser-facing Host header so AdminSecurityHeadersMiddleware
  // Same-Origin CSRF validation matches Origin/Referer on POST requests.
  const incomingHost = req.headers.host ?? `localhost:${PORT}`;
  forwardedHeaders.host = incomingHost;
  forwardedHeaders["x-forwarded-host"] = incomingHost;
  forwardedHeaders["x-forwarded-proto"] = forwardedHeaders["x-forwarded-proto"] ?? "http";

  if (session) {
    forwardedHeaders["x-ms-client-principal"] = session.base64Standard;
    forwardedHeaders["x-ms-client-principal-idp"] = "aad";

    const principalName = findClaim(session.principal, ["preferred_username", "email", "name"]);
    if (principalName) {
      forwardedHeaders["x-ms-client-principal-name"] = principalName;
    }

    const principalId = findClaim(session.principal, ["oid"]);
    if (principalId) {
      forwardedHeaders["x-ms-client-principal-id"] = principalId;
    }
  }

  const transport = UPSTREAM_URL.protocol === "https:" ? https : http;
  const upstreamReq = transport.request(
    {
      protocol: UPSTREAM_URL.protocol,
      hostname: UPSTREAM_URL.hostname,
      port: UPSTREAM_URL.port || (UPSTREAM_URL.protocol === "https:" ? 443 : 80),
      method: req.method,
      path: `${requestUrl.pathname}${requestUrl.search}`,
      headers: forwardedHeaders,
    },
    (upstreamRes) => {
      res.writeHead(upstreamRes.statusCode ?? 502, upstreamRes.headers);
      upstreamRes.pipe(res);
    },
  );

  upstreamReq.on("error", (err) => {
    console.error(`[easyauth-emulator] Upstream error (${UPSTREAM_URL.origin}): ${err.message}`);
    if (!res.headersSent) {
      res.writeHead(502, { "Content-Type": "text/plain; charset=utf-8" });
      res.end(
        `Easy Auth emulator could not reach Admin Function App at ${UPSTREAM_URL.origin}.\n` +
          `Start EstateDataCollection.AzureFunctions.Admin locally (port 7072) and retry.\n\n` +
          `Error: ${err.message}\n`,
      );
    }
  });

  req.pipe(upstreamReq);
}

const server = http.createServer(async (req, res) => {
  try {
    const requestUrl = new URL(req.url ?? "/", `http://${req.headers.host ?? `localhost:${PORT}`}`);
    const cookies = parseCookies(req.headers.cookie);
    const session = decodePrincipalFromCookie(cookies[SESSION_COOKIE_NAME]);

    const handled = await handleAuthRoutes(req, res, requestUrl, session);
    if (!handled) {
      proxyRequest(req, res, requestUrl, session);
    }
  } catch (err) {
    console.error(`[easyauth-emulator] Unhandled error: ${err.message}`);
    if (!res.headersSent) {
      res.writeHead(500, { "Content-Type": "text/plain; charset=utf-8" });
      res.end("Internal Easy Auth emulator error.");
    }
  }
});

server.listen(PORT, "0.0.0.0", () => {
  console.log(
    `[easyauth-emulator] Listening on http://localhost:${PORT} -> ${UPSTREAM_URL.origin} ` +
      `(unauthenticatedAction=${UNAUTHENTICATED_ACTION}, allowedTenant=${ALLOWED_TENANT_ID})`,
  );
});
