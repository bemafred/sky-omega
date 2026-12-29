# ADR-070: Mercury's Own HTTP Server, on Sockets

**Status:** Accepted — 2026-12-28

Drafted by zbook on 2026-12-28, on Martin's word the same day, after the trial behind IIS
([ADR-069](ADR-069-mercurys-own-page-and-a-store-behind-a-web-server.md) D7), and accepted by him that day ("ADR's
accepted."). Where a question has a proposal, the proposal is what was accepted.

**D9, HTTPS, was written out on 2026-12-29 and accepted by Martin that day** ("Yes"), with the proposals of Q6, Q7
and Q8. D6 was amended the same day, on his yes. **D9 was amended the same day:** Mercury serves TLS 1.2 and TLS 1.3
alone, on his word ("Yes. We mind security and do what we are obliged to."), after Q8 was measured.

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

**Corrected 2026-12-29.** ADR-009 does not exclude ASP.NET Core from mercuryd: its rule is the substrates', and the
tools at the top already carry packages (ADR-009's amendment of 2026-12-29, the host layer). So Kestrel for
mercuryd was weighed after all, measured, and not taken ([ADR-071](ADR-071-mercuryds-endpoint-on-kestrel.md)). The
reasons that stand:

- **The core needs a listener, and the core is BCL only.** The `mercury` command line, mercury-mcp, `SolidServer`,
  the tests and whoever uses Mercury as a library listen through it.
- **One server in every tool gives every way of running Mercury the same abilities.** Martin, 2026-12-29: "All
  variants of deployment should be a choice. [...] And we must mind certificates and users as a choice." A second
  server in mercuryd would give certificates to one tool, and be a second thing to keep in step.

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

## Decisions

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
- **Loopback has one name in three spellings** (amended 2026-12-29, on Martin's question whether `localhost` and
  `127.0.0.1` are not the same thing). A server that listens on a loopback address answers to `localhost`,
  `127.0.0.1` and `[::1]` alike, whichever it was given. They say the same thing, this machine from itself, and no
  page of another site can have one of them as its name, so refusing one protected nothing: as first built, a
  server given `localhost` answered `http://127.0.0.1:3032/` with 400. Off loopback the three are refused like any
  other name.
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

### D9. HTTPS, in every tool that serves HTTP

**Accepted 2026-12-29.** As accepted on 2026-12-28 this decision was three lines: the same server over `SslStream`,
a certificate and key from PEM files, built after the trial behind IIS. Written out on Martin's word, after he chose
HTTPS on this server over Kestrel in mercuryd (ADR-071), and accepted by him as written out.

- **Two options, in every tool that serves HTTP** (`mercury`, `mercury-mcp`, `mercuryd`): `--certificate <file>` and
  `--certificate-key <file>`, both PEM. The certificate file holds the certificate, and after it the authority's
  intermediate certificates when it has them, as authorities hand it out.
- **Where the certificate comes from is the operator's:** an authority of one's own, Let's Encrypt, a cluster's
  secret. Nothing of ours assumes one source, and nothing of ours fetches one.
- **With a certificate the endpoint is HTTPS only,** on the port it has, on every address it listens on. There is
  no HTTP beside it: a second port is a second thing to close. A client that speaks plain HTTP to it is closed.
- **Without one it is HTTP,** as today. That stays right on one machine, and behind what encrypts in front.
- **Under `--iis` the two options are refused.** IIS has the certificate, and its module speaks plain HTTP to
  loopback.
- **The encryption is the system's,** through .NET's `SslStream`. We write no cryptography, and we choose no
  cipher: the system's own, which its updates keep. The server offers HTTP/1.1 and nothing else.
- **Mercury serves TLS 1.2 and TLS 1.3, and no older version** (amended 2026-12-29). They are the two in service:
  RFC 8996 withdrew TLS 1.0 and 1.1 in 2021 ("MUST NOT be used"). D9 first left the versions to the system too.
  Measured, the system serves the withdrawn two on macOS and on Windows, and on Linux where its OpenSSL is set to
  (Q8). So this one choice is Mercury's, the same on every system, and no setting of the system brings the old
  versions back. Where the system has no TLS 1.3 for a server, as .NET on macOS, it is TLS 1.2 alone.
- **The handshake is under D3's limits:** it has the time the headers have, and a connection whose handshake fails
  is closed.
- **A start that cannot serve HTTPS fails** (D8), in Mercury's words: a file that is not there or cannot be read,
  one that holds no certificate or no key, a key that is not the certificate's. Exit code 1, with the store closed.
- **The start says what it serves:** the `  HTTP:` line reads `https://`, and a line beside it gives the names the
  certificate is for and its last day. Mercury does not check that the certificate names the endpoint: the two
  lines stand beside each other, and a client says so at once.
- **A renewed certificate takes effect at a restart.** Reading it again while running is built the day a restart is
  too much.
- **The key file is protected by its file rights,** which are the operator's. A key under a passphrase is not read.
- **For whoever uses Mercury as a library:** an option of `SparqlHttpServerOptions` that holds the certificate with
  its key, in .NET's own types. No new public type of ours.
- **Everything above the encryption is unchanged:** what is read and refused (D2), the names (D6), the stop (D7),
  the refusal of another site's page (ADR-069 D2). Their tests run over HTTPS too.

Not in D9: keys for clients and logins, which get a decision record of their own; a redirect from HTTP; a
certificate from Windows' certificate store; trusting an authority of one's own when Mercury is the client
(`SERVICE`, `LOAD`), which is done in the system's trust store.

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
- **Q6. A certificate that is past its last day at the start** (D9). Proposed: the endpoint is served, and the
  start and the store's log say so. Its HTTPS clients refuse it either way; a refused start would take the attach
  socket down with it.
- **Q7. A key from a PEM file on Windows** (D9). Measured on omega-windows, 2026-12-29 (Windows 11 arm64, .NET
  10.0.16 and 11.0.1): Windows' TLS does not serve with a key as .NET reads it from PEM. Every handshake fails, with
  "no credentials available" on the server's side. The certificate is given to the system once more, in PKCS#12
  form, into the key store of the user the tool runs as; Microsoft's own server does the same. That needs Windows'
  protection of the user's data, which a login without a password does not have: over ssh with a key the import
  fails with access denied (`0x80090010`), and the tool says so and exits 1. The key is in the store while the
  certificate lives; the tools dispose of it at their stop, and a kill leaves it there.
  **In a login at the machine they pass.** Martin ran the HTTPS test classes there the same day, in his own
  session: Mercury.Hosting.Tests' 12 of 12, the test of D9's TLS versions among them, and Mercury.Tests' 86 of 87.
  zbook's only login there is ssh with a key, where they cannot pass.

  **The one that failed showed what .NET does with an intermediate on Windows.** Windows' TLS sends the
  certificates it finds in the system's stores. So .NET puts an intermediate that a server is given into the store
  of intermediate authorities, the machine's when the tool may write there and else the user's, and nothing takes
  it out again (`SslStreamCertificateContext`, read in dotnet/runtime). That makes no certificate trusted: trust is
  the root's store, which is not written. What follows:
  - After Mercury has served with a certificate's file on Windows, the file's intermediates are in that store, and
    stay when Mercury stops. Mercury does not take them out: it cannot tell one it brought from one that was there.
  - A certificate's file without its intermediate is then served with the intermediate all the same, when an
    earlier start brought it.
  - The tests' own authority takes its intermediate out when a test is over, and a test on Windows holds that. The
    test that failed asked a client to refuse a certificate without its intermediate, with an authority whose
    intermediate another server had been given; it has an authority of its own now. Martin ran the classes again
    there, the same day, with that change: Mercury.Tests' 88 of 88, Mercury.Hosting.Tests' 12 of 12, and no
    intermediate of the tests' left in the store after them.
- **Q8. Which TLS versions each system serves** (D9). Measured 2026-12-29, with no version chosen, as D9 first had
  it:
  - **Linux** (zbook, .NET 11.0.1, OpenSSL 3.5.5): 1.3 and 1.2 are served, 1.1 and 1.0 refused.
  - **macOS** (macbook, macOS 26.4.1, .NET 10.0.15 and 11.0.0): 1.2, 1.1 and 1.0 are served, and 1.3 is not.
  - **Windows** (omega-windows, Windows 11 Pro 10.0.26300 arm64, .NET 10.0.16, no setting under Schannel's
    `Protocols` key in the registry): 1.2, 1.1 and 1.0 are served. 1.3 was served there the same day (Q7). Asked
    with a ClientHello written byte by byte, with the key in the machine's key store. Microsoft's pages say that
    1.0 and 1.1 are off by default from the Insider builds of 2024, which this build is one of; through .NET, with
    no version chosen, they were served all the same. Why is not looked into.

  So "the system's own" is not one thing. On macOS and on Windows it includes two versions that RFC 8996 withdrew
  in 2021, and D9's reason, that the system's updates keep it, does not hold there. **Decided 2026-12-29, by
  Martin:** Mercury names the versions it serves, TLS 1.2 and TLS 1.3, and still no cipher (D9, amended). Measured
  with a probe that does so: macOS and Windows then refuse 1.0 and 1.1 and serve 1.2, and Linux serves 1.2 and 1.3
  as before, also under an OpenSSL configuration that lets the old versions in. Built the same day: one line in
  `HttpServer`, and a test that asks mercuryd for each version with a ClientHello written byte by byte.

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
4. **The trial behind IIS again** (ADR-069 D7), with mercuryd itself. Done 2026-12-29, with IIS's module for
   ASP.NET Core and mercuryd's `--iis` ([runbook](../../operations/runbook-mercuryd-iis.md), "What is measured").
5. **HTTPS** (D9):
   1. **The server:** the encryption under the connection, with tests that speak TLS to its socket, with a
      certificate the test makes with .NET's own library. Each rule of D9 with the mutation that undoes it.
      Built 2026-12-29, on Linux.
   2. **The options** in the three tools, the start's lines, and the words of a failed start. Built 2026-12-29, on
      Linux.
   3. **Three platforms:** CI, and a run on omega-windows and on macbook before the push (Q7, Q8). Run 2026-12-29:
      macbook passes; on omega-windows the HTTPS tests pass in a login at the machine (Q7: one failed at first,
      by the test's own fault, and passes since), and not in a login over ssh with a key.
   4. **Documents:** a certificate in the runbooks, the SPARQL reference, the API examples, the tutorial. Written
      2026-12-29, from Linux's measurements.

## What the building of HTTPS added (2026-12-29)

Steps 5.1, 5.2 and 5.4 are built, on Linux (zbook), and pass on macOS (macbook: the HTTPS tests, and the whole
suites), and on Windows in a login at the machine (Q7). These came up while building, and add to D9:

- **The endpoint says `https://` of itself.** A request's address is built from its `Host` and its target; over
  HTTPS it is an `https://` address, and so are the service description's and the check that a page is the
  endpoint's own. A target that is a whole address is taken as an `https://` one, and an `http://` one is refused
  with 400.
- **A request in plain HTTP to an HTTPS endpoint gets no answer.** The handshake fails on it and the connection is
  closed; curl says `Empty reply from server`. A status in plain HTTP would be an answer outside the encryption,
  and D9 has no HTTP beside HTTPS.
- **A stop does not wait for a handshake,** and a handshake has the time a request has to arrive (D3), from the
  connection's first byte or none.
- **The close in order** (D7) sends TLS's own end before the connection's, within the time a closing connection has.
- **The intermediates are sent as the file gives them,** and no certificate is fetched from the network to fill a
  chain in. A root in the file is left out, as TLS has it.
- **The certificate's names** in the start's line are its DNS names and its addresses; a certificate without them,
  its subject's name.
- **Which keys.** An RSA key and an elliptic-curve (ECDSA) key are read, in the forms OpenSSL writes them (`BEGIN RSA
  PRIVATE KEY`, `BEGIN EC PRIVATE KEY`, `BEGIN PRIVATE KEY`). An Ed25519 key is not: .NET's reading of a certificate
  with its key from PEM does not take one (measured on .NET 11.0.1), and the start fails saying so.
- **The certificate is read before the store is opened,** in each tool: with files that cannot serve HTTPS no store
  is made and none is locked.
- **`mercury` and `mercury-mcp` listen on `localhost` alone,** with a certificate as without. The options give them
  HTTPS on their own machine. Whether they are to listen on a network is another question, and not D9's.
- **Q6 is built as proposed:** a certificate past its last day, or not yet valid, is served, and the start and the
  store's log say why clients refuse it.
- **Q7 is measured:** on Windows the certificate is given to the system once more, in PKCS#12 form. Without that,
  a mutation, every handshake fails there. A start in a login that cannot write the key first ended with an
  unhandled exception; it now says why in Mercury's words and exits 1, with no store made.
- **The certificate has an end.** `EndpointCertificate` is disposed when its tool has stopped, which on Windows
  takes the key out of the user's key store.
- **Q8 is measured on Linux, macOS and Windows, and they differ:** see Q8. D9 was amended on it: Mercury serves
  TLS 1.2 and TLS 1.3 alone.
- **A library's certificate** is `SparqlHttpServerOptions.Certificate`, .NET's own `SslStreamCertificateContext`. The
  class that reads the two files and says why they cannot serve, `EndpointCertificate`, is in Mercury.Serving, with
  the tools.
- **Not held by a test,** because no code of ours decides it: which key forms .NET reads, and whether a system
  has TLS 1.3. Both are measurements, in the [Linux runbook](../../operations/runbook-mercuryd-linux.md) and in Q8.

## What the building added (2026-12-28)

Steps 1 and 2 are built. These came up while building, and add to the decisions above:

- **D3, a time for a response to be taken in.** A client that asks and then reads nothing held its response for
  ever, and with it a stop, which waits for the responses in progress. Each part of a response (64 KiB) now has 30
  seconds to be taken in, and past it the connection is ended.
- **D6, an address that two hosts stand for is bound once.** `--listen localhost --listen 127.0.0.1` names 127.0.0.1
  twice, and so does an address beside a name that stands for it. Bound for each, the second finds the port in use.
  The hosts that are every address (`+`, `*`, `::`, then `0.0.0.0`) are bound first, and an address that a socket of
  the server already holds on the port is passed by.
- **D6, port 0 is one port.** The system chooses it for the first address, and the others take it. When it is taken
  on one of them the start is made again, up to eight times.
- **D7, which connections wait for their client.** A connection whose requests were all read is closed by the
  server alone: nothing is unread, so nothing is reset. After a refusal the client may still be sending what the
  server did not read; there the server closes its side, reads and drops what still comes, and lets the connection
  go when the client closes or after one second. Linux keeps what a connection received before a reset, so the loss
  this prevents shows only on the other platforms (Step 3).
- **D7, seen from a client.** A new connection during the stop is refused by the system. `HttpListener` answered it
  503. A query whose `SERVICE` goes back to its own stopping endpoint now fails saying the connection was refused.
- **Not held by a test,** because a test cannot bring them about: the start made again when the chosen port is taken,
  a listen that is refused after its bind, and a name's address that is not the machine's being passed by.
- **A socket that is bound and does not listen holds its port against some binders only, on Linux.** At the bind of
  a TCP socket .NET sets `SO_REUSEADDR` on Linux and macOS (`SystemNative_Bind`, so that a port in `TIME_WAIT` binds
  as on Windows), and with it Linux binds a port again that another socket is bound to and does not listen on; a
  binder without the option is refused. So between its bind and its listen the server holds its port on Windows and
  macOS, and on Linux against binders without the option; what claims the port on Linux is the listen, and a listen
  that is refused says the port is in use. The test that a failed start closes the sockets it had bound binds with
  a socket of no named protocol, which .NET adds no option to: the mutation is caught on all three platforms.
- **Held on Windows only:** that a refusal is not lost when the client has sent more than the server read. Without the
  wait after a refusal the test fails on omega-windows; on Linux and macOS it passes either way, since they keep what
  a connection received before its reset.
- **D8, a port in use, is the system's judgement, and macOS judges differently.** Linux and Windows refuse a start on
  every address (`+`) when another socket holds one address of the port. macOS lets both listen, and gives the one
  address's connections to the socket that holds it: there the start succeeds, as the system refused nothing. A
  start on the very address another holds is refused on all three. A test holds each of these, and .NET has no
  option that changes it on Linux or macOS (`ExclusiveAddressUse` changes nothing there; on Windows it is what makes
  the start on every address refused). Measured with a probe on zbook, macbook and omega-windows, 2026-12-28.
- **Q1's option** for the body's limit is not built yet.
- **Q5, speed, measured on zbook** against mercuryd 1.13.0, both Release, a small SELECT, the third round of each
  run: one kept connection 5,200 to 5,400 requests a second (1.13.0: 5,500 to 5,600); 16 kept connections 23,900
  to 24,100 (22,000 to 22,400); a connection for each request 2,700 to 2,800 (2,600 to 2,900). A small response is
  sent in one write: with its head and body in two, 16 kept connections gave 20,700 to 20,800.

## Evidence

In zbook's memory: `finding-2026-12-28-httplistener-cannot-run-behind-httpplatformhandler`,
`finding-2026-12-28-https-on-sockets-bcl-only`, `finding-2026-12-28-endpoint-as-a-stranger-sees-it`,
`finding-2026-12-26-listener-close-looks-hosts-up`, `obs-2026-11-22-http-sys-stop-resets`,
`obs-2026-11-22-managed-close-after-stop-rebinds`, `obs-2026-11-23-free-port-race`, `obs-2026-11-24-taken-port-codes`.
The probes: [http-listener-stop](../../../tools/probes/http-listener-stop/README.md),
[free-port-race](../../../tools/probes/free-port-race/README.md).
On zbook: `~/diag/iis`, the recording program and what it recorded. On omega-windows: `C:\mercury-trial`.
