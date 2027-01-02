# Running behind a reverse proxy

Javbuddy has no login of its own. A reverse proxy is how you give it HTTPS, a hostname and, if you want one, authentication. This page covers what the proxy has to do for Javbuddy to work, with nginx, Caddy and Traefik examples.

## Requirements

- **Host root only: `https://javbuddy.example.com/`, never `https://example.com/javbuddy/`.** Javbuddy doesn't support a sub-path (a "URL base" as in Sonarr or Radarr). The web UI is built for `/`: its `<base href="/">`, its asset and image URLs and its cookies are all root-absolute, and there is no setting to change that. Give it its own hostname (a subdomain) instead, or its own port. Sub-path hosting isn't planned; if it ever comes, it will be an addition that doesn't change a root deployment.
- **Your host name in `AllowedHosts`.** Most proxies, and the examples below, pass on the name you opened. Javbuddy refuses a name it doesn't know with a 400, so set `AllowedHosts: "javbuddy.example.com"` in Javbuddy's environment (see [Host names](configuration.md#host-names)). A proxy that sends the upstream address as `Host` instead (nginx without `proxy_set_header Host`) needs no setting for an IP address or a name without a dot. Javbuddy then can't tell which name was opened, so make sure that proxy only answers to your own names.
- **WebSocket upgrade.** The UI is Blazor Server: every page keeps a SignalR connection to the server, over a WebSocket. A proxy that doesn't pass `Upgrade`/`Connection` headers makes the page load, then show "Attempting to reconnect" or stay unresponsive. (Blazor falls back to long polling, which is slower and also needs the timeouts below.)
- **`X-Forwarded-Proto` and `X-Forwarded-Host`.** Javbuddy builds absolute links for clients outside the page: the OpenAPI document's server (`/api/docs`) and DeoVR's JSON. Behind a proxy that terminates HTTPS, those must be `https://your-host/…`, so the proxy has to tell Javbuddy the original scheme and host. `/mcp` compares them with the address of a web page that calls it, and refuses the page when they differ (see [Connecting a client](configuration.md#connecting-a-client)). If you open Javbuddy on a port other than 443 or 80, `X-Forwarded-Host` has to include it. nginx needs the headers set explicitly, Caddy and Traefik send them by default.
- **Long timeouts.** The SignalR connection and video streams (`/stream`, which supports range requests, so seeking works) are long-lived. Raise the proxy's read/send timeouts to an hour or more, and turn response buffering off for streams.
- **Request size.** Uploads from the web UI go over the SignalR connection, not as HTTP bodies, so they don't meet the proxy's body limit. The API does: `POST /api/v1/actors/{id}/photos` takes up to `ImageUpload__MaxBatchFiles` files (500) of up to `ImageUpload__MaxSizeMb` (20 MB) each in one request, about 10 GB. That product (at least 4 GB) is also Javbuddy's own limit for the whole request, video clips included. Allow large bodies on `/api/` (nginx: `client_max_body_size 0`) or lower the two settings and split batches.

## Forwarded headers and who is trusted

Javbuddy reads `X-Forwarded-For`, `X-Forwarded-Proto` and `X-Forwarded-Host` with ASP.NET Core's forwarded-headers middleware, so `Request.Scheme`, `Request.Host` and HTTPS detection (HSTS) are right everywhere, not just in the links above. It only believes the headers from a **trusted proxy**:

- **By default**, a proxy connecting from a loopback or private address: `127.0.0.0/8`, `::1`, `10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`, `fc00::/7` and `fe80::/10`. That covers a proxy on the same host, in the same Docker network or on your LAN, which is where it sits in a self-hosted setup, so a typical deployment needs no configuration. Headers from a public address are ignored.
- **To trust exactly the proxies you name**, set `ForwardedHeaders__KnownProxies` (IP addresses) and/or `ForwardedHeaders__KnownNetworks` (CIDR ranges, e.g. `172.18.0.0/16`), either as one comma-separated value or one entry per key (`ForwardedHeaders__KnownProxies__0`, `__1`, …). Once either is set, the private-network default no longer applies, only what you listed. An entry that doesn't parse is skipped with a warning at startup; if none parses, the default applies, never "trust everyone".
- `ForwardedHeaders__Enabled=false` turns the middleware off.

Only the nearest proxy's values are used (one hop). `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`, which other ASP.NET Core apps need, isn't needed. If it's set anyway, it changes nothing: the same trust rules apply and the headers are still read once. (Only together with `ForwardedHeaders__Enabled=false` would it take over, and then it trusts every address, so don't combine the two.)

One thing to know about Docker: when you publish a port (`ports: "8080:8080"`), connections from outside the host often arrive from the Docker bridge's address, which is a private one, so a client that reaches Javbuddy's port directly can also be believed. The only effect is on the scheme and host of that request: the links Javbuddy builds for it, and the address that `/mcp` takes for its own. That is the same trust you already give anyone who can reach it (Javbuddy has no login). To be strict, don't publish the port, keep Javbuddy on a Docker network shared with the proxy, and set `ForwardedHeaders__KnownNetworks` to that network's range.

## HTTPS only (HSTS)

On every HTTPS request, so also behind a proxy whose `X-Forwarded-Proto: https` it believes, Javbuddy sends `Strict-Transport-Security: max-age=2592000`, except for `localhost`. A browser that got it opens that host name over HTTPS only, until 30 days after the last visit, and doesn't let you click past a certificate warning.

This applies to the whole host name, **on every port**, but not to its subdomains. If Javbuddy is at `https://nas.example.com` and another service at `http://nas.example.com:8096`, the browser can't open that other service any more. Give Javbuddy its own host name, or have the proxy remove the header: `proxy_hide_header Strict-Transport-Security;` in nginx, `header_down -Strict-Transport-Security` inside Caddy's `reverse_proxy` block, or in Traefik a `headers` middleware with an empty `Strict-Transport-Security` under `customResponseHeaders`. The proxy can also send a value of its own instead.

Removing the header doesn't make a browser forget it. To open plain HTTP on that name before the 30 days are over, have the proxy send `Strict-Transport-Security: max-age=0` in its place and open the page once over HTTPS, or delete the name in the browser (`chrome://net-internals/#hsts` in Chrome). Browsers ignore the header for a plain IP address and over plain HTTP.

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
        proxy_set_header X-Forwarded-Host $http_host;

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

Traefik upgrades WebSockets and sends `X-Forwarded-*` by default. Since Traefik v3 an entry point's `transport.respondingTimeouts.readTimeout` defaults to 60 seconds, which cuts off an API photo upload that takes longer to send; raise it (e.g. `--entryPoints.websecure.transport.respondingTimeouts.readTimeout=1h`, or `0` for none) if you upload large batches through the API. If you've set a `writeTimeout` there, raise or remove it too: it cuts off long video streams. Traefik sets no request body limit unless you add the `buffering` middleware.

## Behind an authenticating proxy

Javbuddy's own routes are open (Javbuddy has no login of its own); an auth proxy (basic auth, Authelia, Authentik, oauth2-proxy, Cloudflare Access) in front of everything protects them. Some clients can't log in through it, so exempt these paths (or the whole host's matching rules) and let Javbuddy's own rules apply:

| Path | Who calls it | Authenticated by |
|---|---|---|
| `/deovr` | The DeoVR player, which can't answer a login page. Only served when DeoVR is enabled. | Nothing: anyone who can reach it can list and stream the library. Exempt it only if you accept that, or expose it on a network you trust. |
| `/mcp` | AI assistants (MCP clients). | `Mcp__Key` when it's set, otherwise `Api__Key`, as `X-Api-Key` or a bearer token (see [MCP server](configuration.md#mcp-server)). |
| `/api/v1` and `/api/docs` | Scripts and other tools. | The API key (the docs pages need none). Exempt it only if your tools can't use the proxy's login. |
| `/healthz/live`, `/healthz/ready` | Container, Kubernetes and uptime probes. | Nothing (they reveal only whether Javbuddy is up). |
| `/metrics` | A Prometheus scraper. | Nothing: reachable by anyone who can reach this path, so restrict it by source address, or keep it off the public proxy and scrape the container directly. |

Everything else is used by the browser pages themselves: the video, subtitle and image routes (`/stream`, `/subtitles`, `/image-cache`, `/actor-image`, `/actor-photo`, `/scene-image`, `/highlight-image`, `/apex-image`, `/trickplay`), backup and clip downloads (`/downloads`), the static assets and the Blazor WebSocket at `/_blazor`. A login that sets a cookie or sends basic-auth credentials with each request works for them, so leave them behind the proxy's login.

With `Api__Key` unset, `/api` answers 404, and with both `Api__Key` and `Mcp__Key` unset (or `Mcp__Enabled=false`) so does `/mcp`, so there's nothing to exempt for them.

## Troubleshooting

- **"Javbuddy doesn't answer to the host name …" (400)**: the name isn't in `AllowedHosts`. The page says what to set.
- **The page loads, then "Attempting to reconnect…" or nothing responds to clicks**: the WebSocket isn't getting through. Check the upgrade headers (nginx) and the timeouts above. In the browser's developer tools, `/_blazor` should show a `101 Switching Protocols` WebSocket request.
- **`/api/docs` or DeoVR show `http://` links, or the browser blocks them as mixed content**: Javbuddy isn't getting `X-Forwarded-Proto` from a proxy it trusts. Check that the proxy sends it, and that the proxy connects from a private address, or list it in `ForwardedHeaders__KnownProxies`.
- **`/mcp` answers 403 to a web page on Javbuddy's own address**: the address Javbuddy sees isn't the one you opened. Mostly the proxy that connects to Javbuddy takes HTTPS but doesn't send `X-Forwarded-Proto: https` (with two proxies in a row, the inner one may send `http`), or isn't trusted, as above; or `X-Forwarded-Host` lacks the port. The warning in Javbuddy's log names both addresses.
- **A 413 on a photo upload through the API**: the proxy's body limit (`client_max_body_size` in nginx), or Javbuddy's own. Javbuddy's is JSON (`application/problem+json`) whose `detail` names the limit; see [Uploading local photos](configuration.md#uploading-local-photos-from-an-assistant).
- **A video stops partway or seeking fails**: a proxy read/send timeout, or buffering of the response.
- **Assets and images 404 under `/javbuddy/`**: sub-path hosting isn't supported; use a subdomain.
