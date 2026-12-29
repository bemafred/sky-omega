# mercuryd

One Mercury store, served by one process until it is stopped, as a service on Linux, macOS and Windows
([ADR-065](https://github.com/bemafred/sky-omega/blob/main/docs/adrs/mercury/ADR-065-mercuryd.md)): SPARQL over HTTP
at `http://<host>:<port>/sparql` (updates at `/sparql/update`, unless `--read-only`), and the REPL at the store's
attach socket. `mercuryd --help` lists the options.

```bash
mercuryd --store shared --profile Graph
```

Without `--listen <address>` it is reached from its own machine alone. There is no authentication.

On Linux it runs as a systemd unit, [`Service/mercuryd.service`](Service/mercuryd.service), which the
[Linux runbook](../../docs/operations/runbook-mercuryd-linux.md) installs.

On Windows it can stand behind a site in IIS, which has the certificate and the login: IIS's module for ASP.NET Core
starts it with `--iis`, and it then answers only what IIS passes on
([IIS runbook](../../docs/operations/runbook-mercuryd-iis.md)).
