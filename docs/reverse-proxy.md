# Running behind a reverse proxy

Javbuddy has no login of its own. A reverse proxy is how you give it HTTPS, a hostname and, if you want one, authentication. This page covers what the proxy has to do for Javbuddy to work, with nginx, Caddy and Traefik examples.

## Requirements

- **Host root only: `https://javbuddy.example.com/`, never `https://example.com/javbuddy/`.** Javbuddy doesn't support a sub-path (a "URL base" as in Sonarr or Radarr). The web UI is built for `/`: its `<base href="/">`, its asset and image URLs and its cookies are all root-absolute, and there is no setting to change that. Give it its own hostname (a subdomain) instead, or its own port. Sub-path hosting isn't planned for 1.0; if it ever comes, it will be an addition that doesn't change a root deployment.
- **WebSocket upgrade.** The UI is Blazor Server: every page keeps a SignalR connection to the server, over a WebSocket. A proxy that doesn't pass `Upgrade`/`Connection` headers makes the page load, then show "Attempting to reconnect" or stay unresponsive. (Blazor falls back to long polling, which is slower and also needs the timeouts below.)
- **`X-Forwarded-Proto` and `X-Forwarded-Host`.** Javbuddy builds absolute links for clients outside the page: the OpenAPI document's server (`/api/docs`) and DeoVR's JSON. Behind a proxy that terminates HTTPS, those must be `https://your-host/…`, so the proxy has to tell Javbuddy the original scheme and host. nginx needs the headers set explicitly, Caddy and Traefik send them by default.
- **Long timeouts.** The SignalR connection and video streams (`/stream`, which supports range requests, so seeking works) are long-lived. Raise the proxy's read/send timeouts to an hour or more, and turn response buffering off for streams.
- **Request size.** Uploads from the web UI go over the SignalR connection, not as HTTP bodies, so they don't meet the proxy's body limit. The API does: `POST /api/v1/actors/{id}/photos` takes up to `ImageUpload__MaxBatchFiles` files (500) of up to `ImageUpload__MaxSizeMb` (20 MB) each in one request, about 10 GB, and video clips in it have no size limit. Allow large bodies on `/api/` (nginx: `client_max_body_size 0`) or lower the two settings and split batches.

## Forwarded headers and who is trusted

Javbuddy reads `X-Forwarded-For`, `X-Forwarded-Proto` and `X-Forwarded-Host` with ASP.NET Core's forwarded-headers middleware, so `Request.Scheme`, `Request.Host` and HTTPS detection (HSTS) are right everywhere, not just in the links above. It only believes the headers from a **trusted proxy**:

- **By default**, a proxy connecting from a loopback or private address: `127.0.0.0/8`, `::1`, `10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`, `fc00::/7` and `fe80::/10`. That covers a proxy on the same host, in the same Docker network or on your LAN, which is where it sits in a self-hosted setup, so a typical deployment needs no configuration. Headers from a public address are ignored.
- **To trust exactly the proxies you name**, set `ForwardedHeaders__KnownProxies__0` (IP addresses) and/or `ForwardedHeaders__KnownNetworks__0` (CIDR ranges, e.g. `172.18.0.0/16`). Once either is set, the private-network default no longer applies, only what you listed.
- `ForwardedHeaders__Enabled=false` turns the middleware off.

Only the nearest proxy's values are used (one hop). Don't set `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`: it trusts forwarded headers from every address, and Javbuddy doesn't need it.

One thing to know about Docker: when you publish a port (`ports: "8080:8080"`), connections from outside the host often arrive from the Docker bridge's address, which is a private one, so a client that reaches Javbuddy's port directly can also be believed. The only effect is the scheme and host in the links Javbuddy builds for that request, which is the same trust you already give anyone who can reach it (Javbuddy has no login). To be strict, don't publish the port, keep Javbuddy on a Docker network shared with the proxy, and set `ForwardedHeaders__KnownNetworks__0` to that network's range.

## nginx

```nginx
# Needed for the WebSocket upgrade; goes in the http {} block.
map $http_upgrade $connection_upgrade {
    default upgrade;
    ''      close;
}

server {
    listen 443 ssl;
    server_name javbuddy.example.com;
    # ssl_certificate / ssl_certificate_key …

    # The API's photo batches (up to 500 x 20 MB, plus video clips without a limit).
    client_max_body_size 0;
    proxy_request_buffering off;

    location / {
        proxy_pass http://127.0.0.1:8080;
        proxy_http_version 1.1;

        proxy_set_header Host $host;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto $scheme;
        proxy_set_header X-Forwarded-Host $host;

        # Blazor Server's WebSocket
        proxy_set_header Upgrade $http_upgrade;
        proxy_set_header Connection $connection_upgrade;

        # Long-lived WebSocket and video streams
        proxy_read_timeout 1h;
        proxy_send_timeout 1h;
        proxy_buffering off;
    }
}
```

`proxy_buffering off` lets video start playing at once and keeps seeking responsive instead of nginx spooling the file to disk.

## Caddy

```caddyfile
javbuddy.example.com {
    reverse_proxy 127.0.0.1:8080 {
        # Stream responses (video, SignalR) as they arrive.
        flush_interval -1
    }
}
```

Caddy upgrades WebSockets, sends `X-Forwarded-*` and sets no body-size limit or response timeout by default, so that's all it needs. (From another container, use its service name instead of `127.0.0.1`.)

## Traefik

File provider, with a router and a service:

```yaml
http:
  routers:
    javbuddy:
      rule: Host(`javbuddy.example.com`)
      entryPoints: [websecure]
      tls: {}
      service: javbuddy
  services:
    javbuddy:
      loadBalancer:
        servers:
          - url: http://javbuddy:8080
```

Or as Docker labels on the Javbuddy container:

```yaml
    labels:
      - traefik.enable=true
      - traefik.http.routers.javbuddy.rule=Host(`javbuddy.example.com`)
      - traefik.http.routers.javbuddy.entrypoints=websecure
      - traefik.http.routers.javbuddy.tls=true
      - traefik.http.services.javbuddy.loadbalancer.server.port=8080
```

Traefik upgrades WebSockets and sends `X-Forwarded-*` by default. Its entry points have no read timeout by default, but if you've set `transport.respondingTimeouts.readTimeout` or `writeTimeout` on the entry point, raise or remove them: they cut off long streams and the WebSocket. Traefik also sets no request body limit unless you add the `buffering` middleware.

## Behind an authenticating proxy

Javbuddy's own routes are open (Javbuddy has no login of its own); an auth proxy (basic auth, Authelia, Authentik, oauth2-proxy, Cloudflare Access) in front of everything protects them. Some clients can't log in through it, so exempt these paths (or the whole host's matching rules) and let Javbuddy's own rules apply:

| Path | Who calls it | Authenticated by |
|---|---|---|
| `/deovr` | The DeoVR player, which can't answer a login page. Only served when DeoVR is enabled. | Nothing: anyone who can reach it can list and stream the library. Exempt it only if you accept that, or expose it on a network you trust. |
| `/mcp` | AI assistants (MCP clients). | Javbuddy's API key (`Api__Key`), as `X-Api-Key` or a bearer token. |
| `/api/v1` and `/api/docs` | Scripts and other tools. | The API key (the docs pages need none). Exempt it only if your tools can't use the proxy's login. |
| `/healthz/live`, `/healthz/ready` | Container, Kubernetes and uptime probes. | Nothing (they reveal only whether Javbuddy is up). |
| `/metrics` | A Prometheus scraper. | Nothing: reachable by anyone who can reach this path, so restrict it by source address, or keep it off the public proxy and scrape the container directly. |

Everything else is used by the browser pages themselves (`/stream`, `/subtitles`, `/image-cache`, `/thumb`, `/trickplay`, `/downloads`, the Blazor WebSocket at `/_blazor`), so a login that sets a cookie or sends basic-auth credentials with each request works for them. Leave them behind the proxy's login.

With `Api__Key` unset, `/api` and `/mcp` answer 404, so there's nothing to exempt for them.

## Troubleshooting

- **The page loads, then "Attempting to reconnect…" or nothing responds to clicks**: the WebSocket isn't getting through. Check the upgrade headers (nginx) and the timeouts above. In the browser's developer tools, `/_blazor` should show a `101 Switching Protocols` WebSocket request.
- **`/api/docs` or DeoVR show `http://` links, or the browser blocks them as mixed content**: Javbuddy isn't getting `X-Forwarded-Proto` from a proxy it trusts. Check that the proxy sends it, and that the proxy connects from a private address, or list it in `ForwardedHeaders__KnownProxies__0`.
- **A 413 on a photo upload through the API**: the proxy's body limit (`client_max_body_size` in nginx).
- **A video stops partway or seeking fails**: a proxy read/send timeout, or buffering of the response.
- **Assets and images 404 under `/javbuddy/`**: sub-path hosting isn't supported; use a subdomain.
