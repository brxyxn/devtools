# Security policy

## Supported versions

Only the latest release gets security fixes. The desktop app updates itself; for Docker, pull
`ghcr.io/brxyxn/devtools:latest` again.

## Reporting a vulnerability

Please don't open a public issue. Report it privately through GitHub instead:
**Security → Report a vulnerability** on this repository
([direct link](https://github.com/brxyxn/devtools/security/advisories/new)).

Include what you found, how to reproduce it and which version and channel (desktop, web or Docker) you used. You
should get an answer within a week. Once a fix is released, the advisory is published with credit to you, unless you
prefer otherwise.

## What counts

DevTools is a local app with no login. These are in scope:

- Another website or another machine reaching the app's local server (`localhost:5024`, the desktop window's port or
  the Docker container) and reading or changing data.
- Secrets (AI provider keys) leaking into logs, responses, exports or the page.
- The updater installing something that is not an official release.
- Malicious input to a tool (JSON, regex, Base64, Mermaid, diff) running code or reading files.

Out of scope: exposing the web app or Docker container to a network on purpose (the README says to bind it to
`127.0.0.1`), and anything that needs someone who can already run code on your machine.
