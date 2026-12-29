# Security policy

## Supported versions

Only the latest release receives security fixes. Its image is scanned every week for known vulnerabilities in the packages it contains, and those of medium severity or higher that a new build fixes lead to a patch release. The packages of Microsoft's .NET base image (such as glibc, OpenSSL and .NET itself) can only be updated once Microsoft has rebuilt that image. FFmpeg is built from source, which the scan can't see; its version is checked by hand for each release.

## Reporting a vulnerability

Please report vulnerabilities privately through GitHub's **Report a vulnerability** button on the repository's **Security** tab (private vulnerability reporting). Don't open a public issue or pull request for it.

Include what you found, how to reproduce it, and the version or commit you tested. You'll get a reply as soon as the maintainer can manage; this is a hobby project, so there is no fixed response time.

## What to keep in mind

Javbuddy has no login of its own. It is meant to run on a network you trust, or behind a reverse proxy that adds authentication. Anyone who can reach it can read and change the library, and can use it to make requests to the services it's configured with (javinizer-go, Prowlarr, qBittorrent, Jellyfin). They can also get the keys of those services. The Settings pages never show a saved key, but that only keeps it off the screen: whoever can open Javbuddy can change a service's address to a server of their own, and **Test connection** then sends the key there. That includes a key set through an environment variable, unless the service's address is set that way too. The keys saved in Javbuddy are also in plain text in every backup, which anyone who can open Javbuddy can create and download. If someone you don't trust had access, replace those keys.

Reports that boil down to "there is no authentication" are known and not treated as vulnerabilities.

A trusted network doesn't keep out a web page you open: it can point its own name at Javbuddy's address (DNS rebinding) and act through your browser. Javbuddy therefore refuses host names it doesn't know. It always answers to IP addresses and local names; list any other name in [`AllowedHosts`](docs/configuration.md#host-names), and don't set it to `*` unless a proxy with a login is the only way in.
