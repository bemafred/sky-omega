# ADR-070: Mercury's Own HTTP Server, on Sockets

**Status:** Proposed — 2026-12-28

Drafted by zbook on 2026-12-28, on Martin's word the same day, after the trial behind IIS
([ADR-069](ADR-069-mercurys-own-page-and-a-store-behind-a-web-server.md) D7). Nothing in it is built.

## Why

Mercury's endpoints listen with .NET's `HttpListener`. The first endpoint outside our own network is a demo on an
organisation's test servers, behind IIS, and IIS cannot start a process that listens with it.

### IIS cannot start mercuryd

Tried on omega-windows, 2026-12-28, with mercuryd 1.13.0 and Microsoft's HttpPlatformHandler: mercuryd started and
said `Ready.`, and the module ended it and started it again about once a second, answering 502.3. The module requires
that the process it started owns the port. On Windows `HttpListener` listens through the kernel's HTTP server,
http.sys, so the port is the System process's (process 4, measured). It is so for every process that uses
`HttpListener`.

### What `HttpListener` has cost us

It is two implementations, http.sys on Windows and managed code on Linux and macOS, and they differ. Each line below
was measured, and each has code or a document that works around it.

| Where | What | When |
|---|---|---|
| Windows | The port is http.sys's, so IIS's module cannot start the process | 2026-12-28 |
| Windows | A name other than `localhost` needs a URL reservation or an administrator | 2026-11-20 |
| Windows | A stop resets connections, and a client loses a finished response it has not read ([limit](../../limits/http-stop-resets-keep-alive-connections-on-windows.md)) | 2026-11-22 |
| Windows | A taken port is said in the system's language, as a file another process uses | 2026-11-24 |
| Linux, macOS | A close looks each host up again, and fails when one no longer resolves: mercuryd never ended at three of elite's restarts, and was killed with its store open | 2026-12-26 |
| Linux, macOS | A close after a stop binds each port again, and throws when it is taken | 2026-11-22 |
| Linux, macOS | A failed start disposes the listener, and a stop of it then hides the start's error | 2026-11-20 |
| Linux, macOS | No HTTPS: it starts on an `https` address and fails each handshake | 2026-12-28 |
| Everywhere | No port 0. Tests take a "free" port and lose it to another now and then; fourteen test files take theirs through a fixture that starts again | 2026-11-24 |
| Everywhere | It cannot tell that a client has left, so a query runs on for nobody ([ADR-060](ADR-060-query-time-limit-and-cancellation.md) Q7) | 2026-10-31 |
| Everywhere | A request has no size limit: one of 200 MB took the process to 876 MB | 2026-12-28 |

### Why our own

ADR-060 Q7 already named the two ways out: "Mercury's own HTTP over `System.Net.Sockets` (BCL only), or ASP.NET Core
(outside the BCL)". [ADR-009](../ADR-009-substrate-dependency-policy.md) excludes the second by origin and by shape.
"If it is worth depending on, it is worth understanding deeply enough to implement" (`CONTRIBUTING.md`).

## Context

### What the servers use of the listener

Read on zbook at `16b08f16`: `SparqlHttpServer` (592 lines) and Mercury.Solid's `SolidServer` (329) reach the listener
through one class, `HttpListenerLoop` (303). Of a request they read the method, the address, the headers, the content
type with its encoding, and the body as a stream. Of a response they set the status, its reason, the content type and
headers, and return the body as bytes, which the loop writes with its length. Nothing else.

### What clients send

Captured on zbook, 2026-12-28, as the bytes that reached a socket:

- **curl** with a body: `Content-Length`. With a body from a pipe (`-T -`): `Transfer-Encoding: chunked` and
  `Expect: 100-continue`.
- **Mercury's own SERVICE call:** `GET … HTTP/1.1` with `Host` and `Accept`.
- **A client that insists on HTTP/2** over plain HTTP opens with the line `PRI * HTTP/2.0`. Browsers speak HTTP/2
  only over HTTPS, and only when the server offers it.

### What IIS's module does to the program it starts

Measured on omega-windows, 2026-12-28: IIS 10.0 and HttpPlatformHandler 1.2, with a recording program of ours on a
socket in mercuryd's place (`recorder.cs`, kept with its recordings in zbook's `~/diag/iis`).

- **Where it must listen.** The module connects to `127.0.0.1`. A program on `127.0.0.1`, or on every address, was
  taken as started. A program on `::1` alone was not: the module ended it after the start's time limit and started it
  again, with a longer wait each time, and the client's request waited for over five minutes without an answer.
- **The process** runs as the pool's own account, without a console, with standard input closed. It is given
  `HTTP_PLATFORM_PORT` and nothing else.
- **The request arrives as the client wrote it:** its `Host` (`demo.example.org` arrived as that), `Origin` and
  `Sec-Fetch-Site`. The module adds `X-Forwarded-For`, the client's address with its port, and `X-Forwarded-Proto`.
- **The body** arrives with its length, or chunked when the client sent it chunked. `Expect: 100-continue` is passed
  on, and the program answers it.
- **The path arrives decoded and tidied; the query does not.** `//sparql/update` arrived as `/sparql/update`,
  `/SPARQL/%75pdate` as `/SPARQL/update`, `/a/../sparql` as `/sparql`, and `/a%2Fb/sparql` as `/a/b/sparql`.
- **One connection carries the requests of many clients,** one after another. When the program closed it, after an
  answer or after three idle seconds, the next request came on a new one and was answered (3 of 3).
- **A client that leaves:** the module closed its connection to the program at once.
- **Answers pass unchanged:** the status and body of a 403, 404, 500 and 503 reached a client on the machine and one
  on another machine as the program wrote them.
- **IIS refuses some requests itself,** and they never reach the program: a body of 40 MB (413; 20 MB passed, the
  default limit is 30 MB), a query string of 2 100 characters (404; 1 900 passed, the default is 2 048), a header
  of 20 000 characters (400), two lengths that differ (400), a length and `chunked` together (502).
- **A stop is a kill.** At a stop of the pool, a recycle and an `iisreset`, the program was ended 1.1 to 1.3 s
  after the request, with no signal, nothing on standard input and no exit handler run. A program made to end at a
  signal got none.
- **A program that dies** is started again at the next request: that request was answered 502 after 2.3 s, the next
  one 200.
- **Under a sub-path,** an application `/stores/demo` has a process of its own, and its program sees the whole path,
  `/stores/demo/sparql`, in the letter case the client wrote.

### HTTPS with .NET's own library

A trial on zbook, 2026-12-28: `TcpListener` and `SslStream`, with a certificate read from PEM files, served curl over
TLS 1.3 and 1.2 on a port the system chose, and saw a client leave during an answer within a second.

## Decisions (proposed)

### D1. One HTTP server, Mercury's own, the same on every platform

- An HTTP/1.1 server on `System.Net.Sockets`, in Mercury, BCL only, internal.
- `SparqlHttpServer` and `SolidServer` run on it. `HttpListenerLoop` goes, and `HttpListener` leaves the code, the
  tests included.
- It does what the loop does today and no more: it reads a request, gives it to the server's respond function, and
  writes the bytes that function returns.

### D2. What it reads, strictly

A request is read as [RFC 9112](https://www.rfc-editor.org/rfc/rfc9112) says, and what it does not say is refused.
A proxy in front and Mercury behind it must read the same request the same way, or a request can be hidden in
another.

- A request line, then headers, each line ended by CR LF. No folded header lines, no space before a header's colon.
- A body by `Content-Length`, or `Transfer-Encoding: chunked`. Both in one request, or two lengths that differ: 400.
- `Expect: 100-continue` is answered before the body is read.
- A request of another HTTP version, the HTTP/2 opening line among them: 505.
- A coding other than `chunked`: 501.
- Every refusal is an answer with its status and Mercury's words, and then the connection is closed.

### D3. Limits

Each has a default, and the server says which limit a request passed.

| Limit | Proposed | Refusal |
|---|---|---|
| The request line and headers | 16 KiB | 431 |
| The body | 16 MiB | 413 |
| The time for the headers to arrive, and for a body to keep arriving | 30 s | 408 |
| The time an idle connection is kept | 2 min | closed |

The values are Q1.

### D4. What it writes

- Every response has its length. A response to HEAD has the length and no body.
- A connection is kept for the next request, unless the request asks otherwise or the stop has begun.
- Requests on one connection are answered one at a time, in order. Nothing is remembered of a connection between
  its requests: behind IIS one connection carries many clients' requests (Context).
- It says no product name or version in a header.

### D5. A client that leaves is seen

While a response is made, the server watches the connection. When the client closes it, the token the respond function
got is cancelled. What a query does with a cancelled token is ADR-060's, which is deferred; this gives it the signal
that `HttpListener` could not.

### D6. Where it listens, and which names it answers to

This keeps the meaning of [ADR-065](ADR-065-mercuryd.md) D4 and replaces its mechanism.

- `--listen <host>` binds the machine's addresses that the name stands for, and the server answers requests that
  name it in `Host`. `localhost` is both `127.0.0.1` and `::1`. `+` and `*` are every address and any name.
- **A request under another name is refused.** This is the protection against a page of another site that points its
  own name at `127.0.0.1`: to the browser such a page is of the same site, so ADR-069 D2 does not see it, and the
  `Host` does. Today it is refused too, with 404 on Linux and macOS and 400 on Windows; the status is Q2.
- `--name <host>` is a name the server also answers to without binding it: the name of what stands in front, a site
  in IIS or a cluster's ingress. It is needed there: IIS passes the client's `Host` on unchanged (Context).
- Behind IIS's module the server listens on `127.0.0.1`. `localhost`, the default, includes it.
- Port 0 is allowed, and the server says which port the system chose. Tests use it, and the "free port" retries go.
- Names are looked up once, at the start. A stop looks nothing up.
- No administrator, no URL reservation.

### D7. The stop

[ADR-065](ADR-065-mercuryd.md) D3 stands: stop taking connections, let the responses in progress finish, then close.
A connection that waits for its next request is closed in order, not reset. A request that arrives on a kept
connection meanwhile is answered 503. The Windows limit above is then closed.

Behind IIS's module there is no stop to act on: the process is killed (Context), and the next start replays the
store's log ([ADR-058](ADR-058-wal-replay-restores-consistent-store.md)). That is ADR-069's to weigh.

### D8. A start that fails

It says why in Mercury's words, the same on every platform: `The port is in use.`, or the address that is not the
machine's. The exception is an `IOException`; today it is `HttpListenerException`, which callers of the public
`SparqlHttpServer` may catch (Q4).

### D9. HTTPS, as a later step

The same server over `SslStream`, with a certificate and key from PEM files that the operator names. Not needed
behind IIS. Built after the trial behind IIS, with its own questions then: reading a renewed certificate without a
restart, and which TLS versions.

## Questions

- **Q1. The limits' values** (D3), and whether an operator can change them. Proposed: the body's limit has an
  option, the others none until someone needs one.
- **Q2. The status for another name** (D6). Proposed: 400, with words that say the name is not this endpoint's.
- **Q3. What IIS's module sends.** Answered 2026-12-28 (Context): the client's `Host`, and the body as the client
  framed it. D2 and D6 hold as written.
- **Q4. The exception of a failed start** (D8) changes for whoever uses `SparqlHttpServer` as a library.
  Proposed: accept it, and say it in the release notes.
- **Q5. Speed.** Not a goal beyond today's. Proposed: measure requests a second before and after, on zbook, and
  explain a loss.

## Not in this ADR

- HTTP/2 and HTTP/3.
- Compressed responses.
- A result written while it is made. Today a result is whole in memory before its first byte is sent
  ([limit](../../limits/unbounded-result-materialization.md)); D4 does not stand in the way of changing that.
- Certificates fetched by the server itself.
- Keys for clients, client certificates, and Windows login in Mercury.
- What a forwarding header says (`X-Forwarded-For` and its kin). Mercury decides nothing by a client's address, and
  reads none of them.

## Steps

1. **The server**, with tests that send bytes to its socket: each rule of D2 and each limit of D3 with the request
   that breaks it, D5 with a client that leaves, D6 with names and port 0, D7 with a stop during a response and with
   a waiting connection. Each test fails under a mutation that undoes what it tests.
2. **`SparqlHttpServer` on it**, then `SolidServer`. Their tests run unchanged where they speak HTTP. The loop's
   start and stop tests are written anew for the server and keep what they hold. `HttpListener` and the "free port"
   retries are gone.
3. **Three platforms:** CI, and a run on omega-windows before the push. Then the Windows limit is closed, ADR-065 D4
   gets a note, and the documents follow.
4. **The trial behind IIS again** (ADR-069 D7), with mercuryd itself.
5. **HTTPS** (D9).

## Evidence

In zbook's memory: `finding-2026-12-28-httplistener-cannot-run-behind-httpplatformhandler`,
`finding-2026-12-28-https-on-sockets-bcl-only`, `finding-2026-12-28-endpoint-as-a-stranger-sees-it`,
`finding-2026-12-26-listener-close-looks-hosts-up`, `obs-2026-11-22-http-sys-stop-resets`,
`obs-2026-11-22-managed-close-after-stop-rebinds`, `obs-2026-11-23-free-port-race`, `obs-2026-11-24-taken-port-codes`.
The probes: [http-listener-stop](../../../tools/probes/http-listener-stop/README.md),
[free-port-race](../../../tools/probes/free-port-race/README.md).
On zbook: `~/diag/iis`, the recording program and what it recorded. On omega-windows: `C:\mercury-trial`.
