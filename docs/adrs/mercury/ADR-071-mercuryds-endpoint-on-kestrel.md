# ADR-071: mercuryd's Endpoint on Kestrel

**Status:** Superseded — 2026-12-29 by [ADR-070](ADR-070-mercurys-own-http-server.md) D9: HTTPS on Mercury's own server, in every tool. Weighed, measured and not taken; it was never accepted. Martin confirmed this status the same day.

**Not taken.** Martin, 2026-12-29, chose HTTPS on Mercury's own server over Kestrel in mercuryd ("Not taken", at the
end). This record stays for what it measured, and as the reason. Its text below is as it was proposed.

Drafted by zbook on 2026-12-29, on Martin's word the same day, after his questions: "We have a BCL-only rule but it
is not as strict as we interpreted it, is it?" and "Why would we not use Kestrel? Is the placement of mercuryd in the
architecture what's bothering us?" It needs the amendment proposed in
[ADR-009](../ADR-009-substrate-dependency-policy.md) (the host layer) to be accepted first.

**The trial behind IIS, the same day, took away one of its reasons** (Q1, and "Where this leaves the proposal" at
the end). Read that section before deciding.

**The need was named the same day.** Martin, after the three small things were built: "Let's do Kestrel as well. So
we get a standalone server for elite that can use certificates?", and then: "We are not targeting a specific
scenario here. [...] All variants of deployment should be a choice. [...] And we must mind certificates and users
as a choice." So the closing section's argument, that no scenario of the day needs Kestrel, does not decide this:
a mercuryd that faces a network with nothing in front of it, with a certificate of its own, is one of the ways
Mercury must be possible to run. D1, D5, D6, Q3 and the steps were revised to it, and "The need, named" at the end
says what changed.

## Why

mercuryd is the tool that is exposed: on a network, behind IIS, in a cluster, and one day with HTTPS and logins of
its own. [ADR-070](ADR-070-mercurys-own-http-server.md) gave it Mercury's own HTTP server, and said that
ADR-009 excludes ASP.NET Core. That was read too strictly.

### The rule is the core's

- ADR-009 rejects "BCL only" taken literally, and its scope is the substrates.
- The tools at the top already carry packages it names as excluded, by a convention no ADR states as a rule:
  the Generic Host in mercury-mcp and mercuryd, the MCP SDK in mercury-mcp
  ([ADR-019](ADR-019-global-tool-packaging.md), [ADR-065](ADR-065-mercuryd.md): "Packages from outside the BCL come
  in at the top only"). mercuryd 1.13.0 carries 31 DLLs that are not ours.
- So ADR-009 never excluded ASP.NET Core from mercuryd. It was not weighed there, and ADR-070 has no alternatives
  section.

### What was in the wrong place

Not mercuryd, which is at the top, on the host that Kestrel was made for. The listening is: `SparqlHttpServer` is a
public type of the core that both speaks the SPARQL protocol and opens the sockets. So the choice of a transport
became a choice for the core, and the core's rule governed mercuryd's face to the network.

The core still needs a listener of its own: the `mercury` CLI serves HTTP with no host, the tests start endpoints in
their own process, and `SparqlHttpServer` is public. `HttpListener` had to leave it whatever mercuryd uses (ADR-070,
Why). ADR-070's server stays, as the core's listener.

### What mercuryd gains

- **A server that Microsoft answers for.** We wrote an HTTP parser and checked it with 112 tests on three systems.
  Kestrel has years of hostile use behind it, and its fixes come with the .NET updates we install anyway.
- **HTTPS on every system**, without our writing ADR-070 D9.
- ~~IIS's own module for ASP.NET Core, in place of the generic one that kills the process at every stop.~~
  **Not Kestrel's gain.** Measured 2026-12-29: that module starts mercuryd and stops it in order on Mercury's own
  listener too (Context, and Q1).
- **A road to logins we do not write:** Windows login and tokens are ASP.NET Core's middleware. Not in this ADR.

## Context

Measured on zbook, 2026-12-29, .NET 10.0.16.

### Kestrel, bare, against ADR-070's decisions

A probe: Kestrel with no host and no middleware, and bytes sent to its socket.

| ADR-070 | Kestrel |
|---|---|
| D2, strict reading | No `Host`, two `Host`s, two lengths that differ, a folded header, a space before the colon: 400. Another version: 505. |
| D2, HTTP/1.0 refused | **HTTP/1.0 is answered**, and the connection closed unless the client asks to keep it. nginx has long passed requests on as HTTP/1.0 by default, so this is what a cluster's ingress may send. |
| D2, a length and chunked together: 400 | **Accepted:** chunked wins, and the connection is closed after the response. RFC 9112 6.1 allows both. |
| D2, lines end with CR LF | **A line ended by LF alone is accepted.** RFC 9112 2.2 allows it. |
| D3, limits | Headers 32 KiB (431), a request line 8 KiB (414), 100 headers, a body 30 MB (413), 30 s for the headers (408), a kept connection 130 s, a body slower than 240 bytes a second for 5 s (408). All have options. Its clock is coarse: a limit of 2 s took effect at 4 s. |
| D3, a response must be taken in | Looser: a client that read nothing of 64 MiB was not cut off within 30 s. The rate has an option (Q4). |
| D4, responses | A length where the app gives one, chunked where it does not, `HEAD` without a body, requests answered in order. |
| D5, a client that leaves | The request's token is cancelled within 6 ms, also when the client only closes its sending side. |
| D6, the name is checked | **Not checked:** a `Host` of another name reaches the app. The check moves into the protocol code (D2). |
| D6, port 0 | One address: yes. Two addresses get **a port each**, and `localhost` with port 0 is refused. |
| D7, the stop | No new connection, waiting connections closed at once, the response in progress written, then the stop returns. A request that comes on a kept connection meanwhile is **closed without an answer**, where ours says 503. |
| D8, a failed start | `IOException`: "Failed to bind to address http://127.0.0.1:N: address already in use." An address that is not the machine's is a bare `SocketException`. A start that fails on its second address leaves the first free. |

### Kestrel under mercuryd

A scratch copy of the repository at ADR-070's state, with an endpoint on bare Kestrel in `Mercury.Hosting` over
`SparqlHttpServer`'s own respond function: about 120 lines, chosen by an environment variable, so one build ran both.

| | Own listener | Kestrel |
|---|---|---|
| `Ready.` after | 186 ms | 184 to 188 ms |
| First answer at | 255 ms | 276 ms |
| Memory at `Ready.`, after one query, after the speed run | 53, 57, 82 MB | 54, 62, 84 MB |
| The stop | 32 ms | 32 ms |
| One kept connection, requests a second | 4,800 to 5,400 | 4,200 to 5,200 |
| 16 kept connections | 22,600 to 23,800 | 21,000 to 24,100 |
| A connection for each request | 2,800 to 3,000 | 2,300 to 2,400 |
| Mercury.Hosting.Tests | 64 of 64 | 59 of 64 |

- The five tests that fail hold the words of a failed start, which the trial did not copy.
- **mercuryd's package gets smaller.** With the framework referenced, the package reference to
  `Microsoft.Extensions.Hosting` is a build error: the framework supplies it. mercuryd then carries 3 DLLs that are
  not ours where it carried 31, and those libraries are patched with the machine's .NET, not pinned at 10.0.0.
- **ASP.NET Core's runtime must be installed.** It is on zbook, macbook, elite, omega-ubuntu and omega-windows
  beside every .NET runtime, since an SDK carries it. An install of the runtime alone does not have it.

### Behind IIS's module for ASP.NET Core

Measured on omega-windows, 2026-12-29: IIS 10, the module from Microsoft's hosting bundle 10.0.16, out of process,
first with a recording program in mercuryd's place, then with the scratch mercuryd in three forms: own listener, bare
Kestrel, and a web application with ASP.NET Core's IIS integration.

- **The port comes in the environment**, as `ASPNETCORE_PORT`. `%ASPNETCORE_PORT%` in the arguments is passed as
  written. The module connects to `127.0.0.1`.
- **What it passes on:** the client's `Host`, `Origin` and `Sec-Fetch-Site`, and beside them `MS-ASPNETCORE-TOKEN`,
  `X-Forwarded-For` and `X-Forwarded-Proto`.
- **How it stops a program,** at a stop of the pool, a recycle, an `app_offline.htm` and a restart of IIS:
  1. It sends `POST /iisintegration` with `MS-ASPNETCORE-EVENT: shutdown`.
  2. If the answer is not 202, it sends the console's break signal, which .NET gives a program as SIGQUIT.
  3. A program that has not ended after `shutdownTimeLimit` is killed: 10 seconds unless set, 600 at most.
- **mercuryd ends in order in all three forms,** at each of the four stops: it says `mercuryd stopped.`, the
  store's log has `mercuryd stops`, and the data is there at the next start. The Generic Host handles the signal.
  Microsoft's HttpPlatformHandler, tried the day before, kills at every stop
  ([ADR-069](ADR-069-mercurys-own-page-and-a-store-behind-a-web-server.md) D7).
- **What only the web application form gave:**
  - A request sent straight to mercuryd's port, without the module's token, is answered 400. The other two forms
    answer it.
  - With Windows login turned on in IIS, mercuryd sees the Windows user, from the header `MS-ASPNETCORE-WINAUTHTOKEN`.
- A pool that runs native arm64 failed at first, for a reason of that machine's: IIS loads every registered module
  into each worker, and the HttpPlatformHandler of the earlier trial exists only for x64. The rounds above ran in
  x64 emulation, a pool's default. With that module uninstalled, a native arm64 pool loads the module's arm64 build,
  and mercuryd answers and is stopped in order there too.

### Bare, or a web application

IIS's module and the login middleware need ASP.NET Core's request pipeline, which bare Kestrel does not have. A
program that answers "hello", median of seven starts: bare Kestrel listens after 84 ms with 49 MB; the empty web
application (`WebApplication.CreateEmptyBuilder`, Kestrel, one function, no defaults) after 125 ms with 54 MB, and
the same with IIS's integration added.

## Decisions

Proposals, until accepted.

### D1. mercuryd's HTTP endpoint is Kestrel

- mercuryd listens with Kestrel, in ASP.NET Core's empty web application: no configuration files, no routing, one
  function that every request reaches.
- The `mercury` CLI, mercury-mcp, `SolidServer`, the tests and whoever uses Mercury as a library keep Mercury's own
  listener (ADR-070). The core stays BCL only.
- The form: the web application. It is ASP.NET Core's ordinary entry, it is the Generic Host mercuryd already runs
  on, and it is where login middleware goes the day that is needed (D7).
- mercuryd has one listener, behind IIS too. ASP.NET Core's IIS integration is not added: `--iis` and `IisModule`
  do what mercuryd needs of it (the port, the refusal of what IIS did not pass on, the login handle closed), and
  they hold on either listener, since the refusal is the protocol code's (D2).

### D2. One protocol, two listeners, and what must be the same on both

- The SPARQL protocol code stays in the core, and takes Mercury's own request and response types, as it does since
  ADR-070 Step 2. The host layer reaches it as our other assemblies reach the core's internals. No new public type.
- What an endpoint refuses is the protocol code's to say, not the listener's: a page of another site (ADR-069 D2),
  a `Host` that names another endpoint (ADR-070 D6), an update on a read-only endpoint. The name check moves there
  from the own listener.
- The page and `/status` (ADR-069) are protocol code, so both listeners serve them.

### D3. What the operator sees stays ours

- The `  HTTP:` lines, with the port the system chose.
- A failed start in Mercury's words: "The port is in use.", and the address that is not the machine's by its name.
  Exit code 1, with the store closed.
- The order of a stop: the endpoint first, then the store (ADR-065 D3).
- No `Server: Kestrel` header.

### D4. Kestrel's rules where they differ from ADR-070's

Accepted as they are, for mercuryd: HTTP/1.0 answered; a length together with chunked accepted and the connection
closed; a line ended by LF alone accepted; a request on a kept connection during a stop closed without 503; its
coarse clock. Its limits are set to ADR-070 D3's values where they mean the same (a body of 16 MiB, a kept
connection 2 minutes).

With port 0 and more than one address, mercuryd binds the first, and gives the others the port the system chose, as
the own listener does.

### D5. HTTPS is Kestrel's

- mercuryd's HTTPS is Kestrel's, with a certificate the operator names: two options, a certificate file and its
  key file, both PEM, which is what a certificate authority of one's own, Let's Encrypt and a cluster's secret all
  give. Where the certificate comes from is the operator's, and nothing of ours assumes one source.
- **With a certificate the endpoint is HTTPS only,** on the port it has. There is no HTTP beside it: a second port
  is a second thing to close.
- **Without one it is HTTP,** as today. That stays right on one machine, and behind what encrypts in front (IIS,
  an ingress).
- **TLS versions are the system's,** as .NET leaves them. We set none.
- **A renewed certificate takes effect at a restart** of the service, and the runbook says so. Reading it again
  while running is built the day a restart is too much.
- **The name is checked as before** (ADR-070 D6): `--name` is the name in the certificate.
- ADR-070 D9 and its Step 5, HTTPS in the own listener over `SslStream`, are not built. The tools that keep the own
  listener serve one machine.

### D6. What it requires, and where that is said

- mercuryd requires ASP.NET Core's runtime, of the same version as .NET's. No other tool does (Q3). `install-tools`
  says so when it is missing, and how to get it, and installs the other tools all the same. The server runbook
  installs it by name.
- mercuryd's package drops the libraries the framework supplies.

### D7. Logins are not in this ADR

Encryption and who you are stay with what stands in front, for now (ADR-069 D1). When a need comes for login in
mercuryd itself, it is ASP.NET Core's middleware, and each package it takes is recorded under ADR-009's host-layer
rule.

## Questions

- **Q1. IIS's module for ASP.NET Core.** Answered 2026-12-29 (Context). It starts mercuryd and stops it in order
  in every form, the own listener included, once mercuryd reads its port from `ASPNETCORE_PORT`. It passes the
  Windows login on as a header that the web application form reads.
- **Q2. mercury-mcp.** Proposed: it keeps the own listener. It serves one machine, and nothing it needs is missing.
  The trial ran it on Kestrel too, and it worked.
- **Q3. Where the endpoint's code is.** In `Mercury.Hosting`, mercury-mcp requires ASP.NET Core's runtime too,
  without using it, and its package drops 29 DLLs. In mercuryd's project it does not. Proposed: **mercuryd's
  project.** mercury-mcp is what is installed outside our machines, from a release, on whatever .NET is there, and
  an install of the runtime alone has no ASP.NET Core. (The first draft proposed `Mercury.Hosting`, "since the
  runtime is wherever our tools are installed", which is true of our machines only.)
- **Q4. A client that takes a response in slowly.** Proposed: Kestrel's rate is set to ADR-070's (64 KiB in 30 s),
  and a stop waits for the responses in progress, bounded by the service manager as today (ADR-065 D8).
- **Q5. Kestrel's own log lines.** The trial discarded them. Proposed: warnings and errors go to the store's log.
- **Q6. macOS and Windows.** The trial ran on Linux only.
- **Q7. Two listeners to keep in step.** The risk this ADR adds. Proposed: the tests that speak HTTP to an endpoint
  run against both, from one source.

## What this changes in ADR-069 and ADR-070

Their texts are changed when this is accepted.

- **ADR-070, "Why our own":** ADR-009 did not exclude ASP.NET Core from mercuryd. The server stands for what it is:
  the core's listener, in place of `HttpListener`.
- **ADR-070 D9 and Steps 4 and 5:** HTTPS is not built on the own listener, and the trial behind IIS is with IIS's
  ASP.NET Core module.
- **ADR-069 D7:** IIS starts mercuryd through its ASP.NET Core module, and its question whether a kill at every
  stop is acceptable is closed: there is none. This holds without this ADR.
- **ADR-069, "Why not a ready-made proxy or web framework":** holds for a proxy program. For the framework, the
  reason given was the rule read too strictly.

## Not in this ADR

- HTTP/2 and HTTP/3, which Kestrel has and nothing of ours asks for.
- Logins, users and rights (D7).
- A result written while it is made ([limit](../../limits/unbounded-result-materialization.md)).

## Steps

1. ~~Q1 on omega-windows, before acceptance.~~ Done 2026-12-29.
2. **The name check into the protocol code** (D2), with its tests on the own listener.
3. **The endpoint on Kestrel** in mercuryd, with the tests of Q7, and the words of D3.
4. **Three platforms:** CI, and a run on omega-windows and on macbook before the push.
5. **Documents:** the runbooks, `install-tools`, the SPARQL reference, ADR-069 and ADR-070 as above.
6. **Behind IIS again,** with mercuryd on Kestrel: the run of `--iis` on omega-windows, and the
   [IIS runbook](../../operations/runbook-mercuryd-iis.md)'s "What is measured".
7. **HTTPS** (D5), with its tests, and the server runbook's part on a certificate.
8. **A mercuryd on HTTPS on one of our machines,** from a prerelease, as the run of the runbook's part.

## Where this leaves the proposal (2026-12-29)

The demo behind IIS, the first need, does not need Kestrel. On Mercury's own listener mercuryd needs three small
things, all our own code:

- read its port from `ASPNETCORE_PORT` when IIS's module starts it;
- refuse a request that does not carry the module's token, when it was given one;
- a runbook that names the module, and sets `shutdownTimeLimit` to the time a store may take to close.

Built the same day, on Martin's word, and run under IIS on a native arm64 pool: mercuryd's option `--iis`, which reads the port and
the token and refuses `--listen` and `--port` beside it; the endpoint's option that asks what stands in front
whether it passed a request on; and [the runbook](../../operations/runbook-mercuryd-iis.md), a draft that says what
is measured. The run found one thing more: with Windows login the module gives the process a handle with each
request, one more held for each. mercuryd closes it, and what mercuryd knows of the module is one class of
`Mercury.Hosting`, `IisModule`. Run under IIS again with the closing: the handles stayed level over 400 requests
with a login, and the module passed on none of the `MS-ASPNETCORE` headers a client sent itself.

What is left of the case for Kestrel:

- **A mercuryd that faces a network with nothing in front of it.** There a server that Microsoft answers for is
  worth more than ours, and HTTPS comes with it.
- **Login in mercuryd itself,** by Windows or by tokens, which is ASP.NET Core's middleware and not code we should
  write.

Neither is needed today: ADR-069 D1 leaves encryption and who you are to what stands in front. Against them stands
Q7, two listeners to keep in step.

zbook's recommendation then: keep this ADR as the worked-out answer for the day one of those two needs comes, and
build the three small things now. ADR-009's amendment stands on its own, since it describes what is.

## The need, named (2026-12-29)

The day came the same day: Martin asked for Kestrel "as well", for a standalone server that can use certificates,
and said that no one scenario is the target: every way of running Mercury is to be a choice, certificates and users
among them. zbook had argued twice from the scenario of the day (the demo behind IIS; elite, which ssh reaches
without a certificate). Neither argument stands against that. What it changed in this text:

- **D1:** the reason for the web application form. It was the refusal of what did not come through IIS, and the
  Windows user. `IisModule` now does the first on either listener, and the second is not needed (D7).
- **D5:** written out: a certificate file and a key file, HTTPS only when they are given, the system's TLS
  versions, a renewed certificate at a restart.
- **Q3 and D6:** the endpoint's code is in mercuryd's project, so that mercury-mcp requires nothing new where it is
  installed outside our machines.
- **Steps 6 to 8:** the run behind IIS again on Kestrel, HTTPS, and a run of it from a prerelease.
- **D7 stands, and is now the gap:** users in mercuryd, as a choice, need a decision record of their own. HTTPS
  says which server it is, and not who the client is.

What did not change: the own listener stays the core's, for the `mercury` CLI, mercury-mcp, `SolidServer` and the
tests, and Q7 stands: two listeners to keep in step, by tests that run against both.

**The order of work.** The own listener and `--iis`, built and measured, are committed first as they are. This ADR
is built on top of that, so that each state is one that ran.

## Not taken (2026-12-29)

Martin asked why there would be two servers, and what "keep in step" meant. The answer decided it:

- **Two servers was never a need of Mercury's.** It followed from wanting Microsoft's server at the network's edge
  while the core, which must listen too, is BCL only and cannot take it.
- **"Every variant a choice" points to one server.** Kestrel would give certificates, and later logins, to mercuryd
  alone. The `mercury` command line, mercury-mcp and whoever uses Mercury as a library would not have them.
- **Nothing measured speaks for the second server:** the same speed, memory, start and stop, and IIS's module
  stops either in order. A result sent while it is made waits on the query engine under both.
- **What Kestrel would have given** is a server Microsoft answers for where strangers reach it with nothing in
  front, and login parts we do not write. Martin weighed that and chose one server.

What is kept from this record: its measurements of Kestrel against ADR-070's rules, the facts of IIS's module, and
the way a listener is joined to the protocol code, one function, should another edge ever be needed. D2's move of
the name check into the protocol code is not made: with one listener it stays where it is.

ADR-009's amendment does not depend on this record: it describes what the tools at the top already carry. Martin
accepted it on 2026-12-29.

## Evidence

In zbook's memory: `finding-2026-12-29-bcl-only-is-the-cores-rule-not-the-hosts`,
`finding-2026-12-29-the-listener-sits-in-the-core-not-mercuryd`,
`finding-2026-12-29-kestrel-measured-against-adr-070`,
`finding-2026-12-29-iis-aspnetcore-module-stops-any-program-in-order`. The probe, the trial's measurements and the
test runs are on zbook in `~/diag/kestrel-trial`, and the trial behind IIS in `~/diag/kestrel-trial/iis`.
