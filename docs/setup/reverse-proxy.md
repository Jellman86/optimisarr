# Running behind a reverse proxy

Optimisarr is a single HTTP service on port `8787`. It can sit behind any reverse
proxy. The one thing you **must** get right is **WebSocket upgrades**: the live
Queue progress, CPU/GPU graphs, and job updates use a SignalR hub at
`/hubs/jobs`, which upgrades to a WebSocket. If the proxy doesn't forward the
`Upgrade`/`Connection` headers, the UI still works but falls back to slower
polling and live updates feel laggy.

Put Optimisarr behind your proxy's authentication (or a trusted network) if it
is reachable from outside. You can also set `OPTIMISARR_ADMIN_TOKEN` for a
built-in bearer-token backstop on the UI, API, and SignalR hub, but it is not a
replacement for TLS, proxy authentication, IP allow-lists, or your normal
internet-facing access controls.

Assume the container is reachable from the proxy as `http://optimisarr:8787`
(Docker network) or `http://127.0.0.1:8787` (host). Adjust the upstream to match.

## Built-in admin token

Set `OPTIMISARR_ADMIN_TOKEN` on the container to require the same token in the
web UI and on API calls. Health probes remain unauthenticated:

- `GET /api/health`
- `GET /api/ready`
- `GET /api/auth/status`

Sonarr and Radarr import webhooks (`/api/arr-webhooks/<id>`) do not use the admin
token either. Each connection's webhook has its own password, sent with HTTP basic
authentication. If your proxy adds its own sign-in, exempt `/api/arr-webhooks/`
from it. See [Import webhook](../integrations/media-servers.md#import-webhook).

API clients should send:

```bash
curl -H "Authorization: Bearer change-this-long-random-token" \
  https://optimisarr.example.com/api/settings
```

After the UI validates a bearer token, Optimisarr issues a derived HttpOnly,
same-site session cookie for native `<video>`, `<audio>`, and `<img>` requests,
which cannot attach bearer headers. Media URLs never contain the admin token.
The cookie is marked Secure when the request reaches Optimisarr as HTTPS; keep
the application behind HTTPS for remote access and forward the original scheme
correctly through the proxy.

## Caddy

Caddy proxies WebSockets automatically — no extra configuration needed.

```caddyfile
optimisarr.example.com {
    reverse_proxy optimisarr:8787
}
```

## Nginx

The `Upgrade`/`Connection` headers are what keep the SignalR WebSocket alive.

```nginx
server {
    listen 443 ssl;
    server_name optimisarr.example.com;

    # ssl_certificate / ssl_certificate_key ...

    location / {
        proxy_pass http://127.0.0.1:8787;
        proxy_http_version 1.1;

        # Required for the SignalR (/hubs/jobs) WebSocket.
        proxy_set_header Upgrade $http_upgrade;
        proxy_set_header Connection "upgrade";

        proxy_set_header Host $host;
        proxy_set_header X-Real-IP $remote_addr;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto $scheme;

        # Don't time out the long-lived hub connection.
        proxy_read_timeout 3600s;
    }
}
```

## Traefik (Docker labels)

Traefik forwards WebSocket upgrades automatically. Add labels to the Optimisarr
service:

```yaml
services:
  optimisarr:
    image: ghcr.io/jellman86/optimisarr:latest
    labels:
      - "traefik.enable=true"
      - "traefik.http.routers.optimisarr.rule=Host(`optimisarr.example.com`)"
      - "traefik.http.routers.optimisarr.entrypoints=websecure"
      - "traefik.http.routers.optimisarr.tls.certresolver=myresolver"
      - "traefik.http.services.optimisarr.loadbalancer.server.port=8787"
```

## Linux worker traffic

The Linux sidecar has a separate dashboard on port 8788. Worker-to-server traffic uses HTTP APIs
and resumable media transfers. See [Linux connectivity and proxy requirements](linux-sidecar.md#connectivity-and-reverse-proxies)
for dashboard access controls, worker authentication and upload limits.

## Subpath hosting

Optimisarr expects to be served from the **root of its hostname** (e.g.
`https://optimisarr.example.com/`), not a subpath like `/optimisarr/`. Its
assets and API are referenced from `/`. Use a dedicated host or subdomain rather
than a path prefix.

## Security headers and iframe embedding

Both Optimisarr and the Linux sidecar dashboard send `X-Frame-Options: DENY` and
`Content-Security-Policy: ... frame-ancestors 'none'`, which blocks embedding the
web UI inside iframes (such as home-lab dashboard frames). Optimisarr deliberately
omits `Strict-Transport-Security` and `upgrade-insecure-requests` so plain-HTTP
LAN access keeps working; configure TLS and HSTS on your reverse proxy when
serving over HTTPS.
