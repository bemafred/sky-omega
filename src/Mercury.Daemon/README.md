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
