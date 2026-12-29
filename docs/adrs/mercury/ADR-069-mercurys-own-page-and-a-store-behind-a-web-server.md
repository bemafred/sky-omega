# ADR-069: Mercury's Own Page, and a Store Served Behind a Web Server

**Status:** Accepted — 2026-12-28

Drafted by zbook on 2026-12-28, from a discussion with Martin the same day, and accepted by him that day ("ADR's
accepted."). Q1 has no proposal and stays open; where a question has a proposal, the proposal is what was accepted.

## Why

Martin, 2026-12-28:

> Mercury supports http but not yet https. http is fine for our internal use but anyone exposing a public endpoint
> should support https as well. […] And there is authorization and authentication as well. We need simplicity, for
> sure. Low dependency unless someone needs something they themselves must control.

> The first external user would be me […]. Strictly for demo purposes. IIS deployment and/or Kubernetes.

> I have been thinking of a web page for mercury. It could display things similar to what we display in :stat and
> status of mercuryd? But nicely. […] Mercury possibly deserves it's own web page. On elite and the shared instance it
> would be nice.

The demo runs on an organisation's internal test servers, managed by those who run the demo, and its data is
invented.

### What an endpoint lets a stranger do today

Measured on zbook, 2026-12-28, on mercuryd 1.13.0 with a scratch store:

1. **A web page of another site uses a local store.** A page open in a browser on the same machine made the browser
   send a query to `http://localhost:<port>/sparql` as an image's address. The query put what it found into the
   address of a `SERVICE` call, and mercuryd sent it to the page's server. A form on the page wrote to the store. No
   answer needs to be read for either, so CORS does not stop them. Shown with Firefox. It holds for `mercury`,
   `mercury-mcp` and `mercuryd` alike.
2. **A query has no time limit.** One ran on at a full core after its client had left. `QueryTimeoutMs` is read by
   nothing ([ADR-060](ADR-060-query-time-limit-and-cancellation.md), Deferred).
3. **A query reaches what the server reaches.** `SERVICE` to a service that listens on the server's `localhost` alone
   came back with the first of its answer. `LOAD <file://…>` read a file of the server into the store, where a query
   reads it.
4. **A request has no size limit.** One of 200 MB took the process to 876 MB.
5. **The update address has many spellings.** `/SPARQL/UPDATE`, `/x/y/sparql/update`, `/sparql/%75pdate` and
   `//sparql/update` all update, so a rule in front that names one spelling is passed by another.

What held: a request with another `Host` is answered 404, and an update sent to the query address is refused.

.NET's `HttpListener` does not do HTTPS on Linux or macOS: it starts on an `https` address and fails each handshake.

### Why not a ready-made proxy or web framework

We write our own. "If it is worth depending on, it is worth understanding deeply enough to implement"
(`CONTRIBUTING.md`); a package moves complexity outside, where it stays
(`docs/architecture/narratives/conclusions.md`); and [ADR-009](../ADR-009-substrate-dependency-policy.md) excludes
ASP.NET Core by origin and by shape, which excludes Microsoft's proxy library built on it.

What stands in front of Mercury at an installation is another matter. IIS and a cluster's ingress are the
installation's own, which "they themselves must control". Mercury must work behind them and must not require them.

## Decisions

### D1. Who does what

- **Mercury speaks HTTP, and knows whether its endpoint may be written to.** `--read-only` is its rule, and it holds
  whatever stands in front.
- **Encryption and who you are belong, for now, to what stands in front:** IIS with Windows login, or a cluster's
  ingress. Mercury has no users and no passwords.
- **Mercury closes what nothing in front can close for it** (D2, D5, D6).
- **One store for each audience.** Who may read or write is decided for a whole endpoint. Rights for one graph would
  have to be built into the query engine.

HTTPS in Mercury itself, and keys for clients that are programs, are not in this ADR (see the end).

### D2. A web page of another site is refused

- A request that a page of another site made the browser send is answered 403, a query as an update is.
- A browser says so in `Sec-Fetch-Site`, for an image's or a link's GET too. Where it leaves that out, which it does
  when the endpoint is neither `localhost` nor HTTPS, a script's request and a form's name their site in `Origin`. A
  program that is not a browser sends neither, and is answered as before.
- `EnableCors` is off by default. On, it lets in the site that `CorsOrigin` names.
- **Not closed:** an image's GET from a page to an endpoint on a network's plain HTTP carries neither header. HTTPS in
  front closes it, since the browser then sends `Sec-Fetch-Site`.

Built on zbook: `SparqlHttpServer.IsFromAnotherSite`, with tests that each fail under a mutation that undoes its rule
(nine). The page of 1 above gets nothing from the build with it, and changes nothing.

### D3. Mercury's own page

- **The process that holds the store serves it,** at the address it already answers on: `GET /`. So `mercury`,
  `mercury-mcp` and `mercuryd` all have it, with nothing more to install or run.
- **It shows** what `:stats` and `systemctl status mercuryd` say (the store's name and profile, quads, atoms, storage,
  the log, the graphs, what serves it and on which .NET, since when, and whether it takes updates), and it has a place
  to ask a query, with the answer as a table.
- **It is hand-written:** one HTML file, one style sheet, one script, and Edgar as `docs/assets` draws him. No
  framework. The files are built into Mercury's assembly.
- **It asks only the address it came from.** A `Content-Security-Policy` header lets it load and ask nothing else, and
  lets no other page frame it. Its own files hold nothing of the store, so a link to it from another site opens it.
- **What the store holds is shown as text, never as HTML.** A shared store holds what others wrote.
- **It is Mira in kind, and lives with Mercury,** as `drhook-viz-tui` lives with DrHook. Omega is the terminal
  application ([Mira ADR-004](../Mira/ADR-004-omega-terminal-first.md)) and is not this.

A first trial is built on zbook. In Firefox it showed the status, a query's rows, an ASK's answer, a CONSTRUCT's
Turtle and a syntax error's message, ran an update, and showed a literal that holds HTML as its text.

### D4. The status address

- `GET /status` answers with JSON: `server`, `runtime`, `started`, `store` (its name, not its path), `profile`,
  `updates`, `quads`, `atoms`, `bytes`, `log` (`transaction`, `checkpoint`, `bytes`), `graphCount`, and `graphs`, at
  most 200 of them.
- It is refused to a page of another site, as a query is (D2).

### D5. The addresses are exact

`/`, `/status`, `/sparql`, `/sparql/update` and the page's files, under the address the listener was given, and no
other spelling. A rule in front that gives writing to one group can then name the one address there is. How a web
server's sub-path is said to Mercury is Q3.

### D6. What a request over HTTP may reach

- `LOAD` of a `file:` address is refused over HTTP. A file path means the server's own files. The REPL keeps it: its
  user is at the machine.
- Whether `SERVICE` and `LOAD` may call any address the server reaches is Q4.

### D7. Behind IIS

- IIS starts `mercuryd` and passes requests on to the port it gives it. **Since 2026-12-29 through Microsoft's module
  for ASP.NET Core,** which mercuryd is told of with `--iis`
  ([runbook](../../operations/runbook-mercuryd-iis.md), with what is measured). The first trial, below, was with
  Microsoft's HttpPlatformHandler; what it showed of that module's stop no longer holds for the way we run.
- **That needs Mercury's own HTTP server.** Tried on omega-windows, 2026-12-28, with mercuryd 1.13.0: mercuryd started
  and said `Ready.`, and the module ended it and started it again, about once a second, and answered 502.3. Its event
  says `Process '…' failed to start. Port = …, Error Code = '-2147023265'`. The module requires that the process it
  started owns the port. On Windows `HttpListener` listens through the kernel's HTTP server, http.sys, so the port is
  the System process's (process 4, measured with mercuryd started by hand), and no process that uses `HttpListener`
  can be started this way. The same listener answers another `Host` with 400 (Q2).
- **What the module does,** measured the same day with a recording program in mercuryd's place
  ([ADR-070](ADR-070-mercurys-own-http-server.md), Context). For the runbook:
  - The process must listen on `127.0.0.1`.
  - **HttpPlatformHandler ends the process by killing it,** at a stop, a recycle and a restart of IIS. The store is
    never closed in order there, and each start replays its log
    ([ADR-058](ADR-058-wal-replay-restores-consistent-store.md)). **The module for ASP.NET Core asks first:** it
    sends the process a stop that mercuryd takes as its own stop signal, and kills only after its time limit, 10
    seconds by default. Measured 2026-12-29: at a stop of the pool mercuryd closed the store and its log said
    `mercuryd stops`. A stop while a long query runs is not measured. The pool's periodic recycle, every 29 hours by
    default, is turned off all the same.
  - IIS's own limits come first: a query string over 2 048 characters is answered 404 and a body over 30 MB 413.
    The site's `requestLimits` raises the first, or a long query in a GET never reaches Mercury.
  - The site's `handlers` section is unlocked. An application under a site that has the handler removes it before it
    adds it, or IIS answers 500.19.
- IIS has the certificate and the Windows login, and its own rules say which group may reach `/sparql/update`.
- **One process for a store:** the application pool must not start a new process before the old one has ended, and
  must not stop it when idle.

### D8. In Kubernetes

After D7: a container image, one replica for a store, and the store on a volume. Mercury maps its files into memory,
and that has not been tried on network storage.

## Questions

- **Q1. Updates from the page.** The trial shows "Run update" where the endpoint takes updates. Keep it, or let the
  page only ask?
- **Q2. What IIS passes on.** Answered 2026-12-28 (D7, and ADR-070's Context): the client's `Host`, so Mercury must
  answer to the site's name (ADR-070 D6); `Origin` and `Sec-Fetch-Site` unchanged, so D2 works behind IIS; and the
  process is killed, so the store is not closed. That was HttpPlatformHandler. Answered 2026-12-29 for the module
  for ASP.NET Core (D7): mercuryd is stopped in order, and killed only past the module's time limit.
- **Q3. A sub-path.** Measured 2026-12-28: an application under `/stores/demo` has a process of its own, and IIS
  passes the whole path on, `/stores/demo/sparql`. With D5 Mercury must then be told its path. Proposed: for the demo
  the site is Mercury's alone, and an option for the path waits until someone needs a sub-path.
- **Q4. Calls outward.** Who can query can make the server send a GET to any address it reaches, and read the first
  4 KiB of a refusal ([ADR-066](ADR-066-a-write-waits-for-the-reads-in-progress.md) D6, accepted for the tailnet). On
  the demo's network that is every internal service the test server reaches. Proposed: `mercuryd` takes an option that
  turns `SERVICE` and `LOAD` to other addresses off, and the demo runs with it.
- **Q5. The graph list's cost.** The page asks for the status every ten seconds, and the status lists the graphs.
  What that costs on a store of billions is not measured.
- **Q6. Turning the page off.** Proposed: no option until someone needs one.

## Not in this ADR

- **Mercury's own HTTP server on sockets,** which D7 needs, and with it **HTTPS in Mercury itself,** for an endpoint
  with nothing in front: [ADR-070](ADR-070-mercurys-own-http-server.md). A trial on zbook served HTTPS from `TcpListener`
  and `SslStream`, .NET's own library alone, and saw a client leave during an answer, which `HttpListener` cannot
  ([ADR-060](ADR-060-query-time-limit-and-cancellation.md) Q7). A server of our own on sockets would also end what we
  have worked around in `HttpListener`: a close that looks hosts up again, a stop that resets connections on Windows,
  no port 0, and the URL reservation on Windows.
- **Keys for clients that are programs,** and a key that `SERVICE` sends. With the above.
- **Windows login in Mercury.** .NET's library has it (`NegotiateAuthentication`); IIS does it for the demo.
- **A query's time limit** (ADR-060) **and a request's size limit.** Both matter for an endpoint that strangers
  reach. For the demo, IIS limits a request's size and time.
- **Rights for one graph.**

## Steps

1. D2, built. Committed on Martin's word.
2. D3 and D4: the trial made whole, with tests.
3. D7: Mercury's own HTTP server first (ADR-070), then the trial on omega-windows again, which answers Q2 and
   Q3, then D5 and the runbook. What the trial needed of IIS so far: the feature with Windows authentication, the
   module (Microsoft's x64 installer, signature checked), the site's `handlers` section unlocked, a pool with no
   managed runtime, no idle stop and no overlapping rotation, and on Windows arm64 the pool's
   `enableEmulationOnWinArm64`, since the module is x64.
4. D6 and Q4.
5. D8.
6. Documents: the tutorials' table of addresses, `sparql-reference.md`, mercuryd's README.

## Evidence

On zbook: `~/diag/origin` (the page of another site, the script that serves it and what its server received),
`~/diag/page` (the trial's pictures and the script that drove Firefox). In zbook's memory:
`finding-2026-12-28-endpoint-as-a-stranger-sees-it`, `finding-2026-12-28-a-page-steals-a-store`,
`finding-2026-12-28-https-on-sockets-bcl-only`.
