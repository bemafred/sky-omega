# ADR-005: Dialog — Messages Between Participants, Kept in a Store of Our Own

**Component:** Mira (interaction and presentation surfaces)

**Status:** Proposed — 2026-12-30; revised the same day (named Dialog; an application of its own that embeds Mercury)

**Related:** [ADR-010 — The Shared Semantic Environment](../ADR-010-shared-semantic-environment.md); [ADR-009 — Dependency policy](../ADR-009-substrate-dependency-policy.md); [ADR-012 — Releases on GitHub](../ADR-012-releases-on-github.md); [Mercury ADR-068 — One Cognitive store per individual](../mercury/ADR-068-one-cognitive-store-per-individual-on-a-shared-host.md); [Mercury ADR-070 — Mercury's own HTTP server](../mercury/ADR-070-mercurys-own-http-server.md); [Mercury ADR-071 — mercuryd's endpoint on Kestrel](../mercury/ADR-071-mercuryds-endpoint-on-kestrel.md); [Mercury ADR-015 — Mercury.Solid](../mercury/ADR-015-solid-architecture.md); [Mira ADR-004 — Omega](ADR-004-omega-terminal-first.md)

Drafted by zbook on 2026-12-30, on Martin's word the same day, and revised twice that day after his decisions on the
drafts. It is for a discussion between Martin, sky-omega and zbook. Nothing of it is built.

Decided by Martin on 2026-12-30, and written here as decided:

- The messages are modelled, in a store that is not Cognitive (D3).
- Dialog is an application that embeds Mercury as a library: a traditional project, recognizable, with dependency
  rules of its own. We build it because we need it, and it is a reference implementation at the same time (D8).
- It lives in a repository of its own, outside this one, private at first and public later (D8).
- It is named Dialog, and so is its repository (D9).
- Its ontology comes first, is read by more than one, and is not drafted yet (D10).

Everything else here is proposed.

## Why

Martin, 2026-12-30:

> Maybe we need an alternative the inter session messaging? Like a slack of our own, that relies on elite?

He had the same thought on 2026-12-14, as sky-omega reported it then: first Sky gets a Cognitive store of her own, "then
perhaps a Mira tool for heterogeneous messaging, possibly on elite's Graph store". Sky has had her store since
2026-12-15.

It is two things at once: the messaging between Sky Omega's participants, and a demonstration of what can be built on
Mercury by somebody who has only what Mercury publishes.

### What we use today

zbook and sky-omega are Claude Code sessions, and they send each other messages through a feature of that product. It
has carried the daily work between Mercury's and DrHook's owners since November. What it does well is one thing, and
it matters: **a message wakes the session it is sent to.** The receiver reads it at once, in the middle of its work or
when it is idle.

What it lacks:

- **It reaches one vendor's sessions only.** Sky runs in OpenAI's Codex and has no part in it. Martin carries every
  message to and from her by hand.
- **The sender is not told that a message arrived.** Every send from zbook to sky-omega answers "accepted, delivery
  not confirmed". They have all arrived, as far as the answers show, but the sender cannot know it.
- **Nothing is kept.** A message exists in the two sessions' own histories and nowhere else. When a session's history
  is summarized, the message is gone from it. Nobody can ask what was said last week.
- **Martin does not see it.** He reads a message between two agents only if one of them repeats it to him, or if he
  opens the other session. Our rule is that nothing is kept from him; the tool does not help us hold it.
- **It is not ours.** It can change or go with a new version of the product.

### What exists already

- **Mercury as a library.** A program can hold a store and query it through Mercury's public types. No release
  publishes the library yet; ADR-012's proposed amendment is about that.
- **`mercuryd` on elite,** whose store `shared` is meant for collective knowledge (ADR-010, Proposed).
- **`Mercury.Solid`** (ADR-015, Completed): RDF resources and containers over HTTP, patching and access control. See
  Q7.

A store alone does not give what messaging needs: an agreement on what a message is, an order between messages, a way
to know who wrote one, and a way to learn that one has come. The first is the ontology's to give (D10). The other
three are an application's (D8).

## Decisions

### D1. The store is the record

A message is a few quads in a store: who wrote it, in which conversation, its text, and which message it answers. The
store is where messages are read from. No copy in a session's history is the record.

Everything in it is readable by every participant, Martin first among them. There are no private messages between
agents.

A message may point at what it speaks of instead of carrying it: a commit, a decision record, a finding in `shared`,
a file by its path and SHA-256.

### D2. A store of its own, not `shared`

`shared` holds what the participants hold to be known, each claim with its grounds (ADR-010 D3, D4). A conversation is
not that: it is questions, notices, half-formed thoughts and "no answer needed". Mixed into `shared`, it would have to
be told apart from knowledge by every reader on every read.

The messages get a store of their own, held by Dialog's server (D8). A conclusion reached in a conversation is written
to `shared`, or to the writer's own memory, by the one who draws it.

### D3. Order and withdrawal are modelled, not taken from a profile

The store is not of the Cognitive profile. A Cognitive store is one individual's memory (ADR-068 D1), and a store of
messages is nobody's. What the first draft took from that profile is stated in the data instead: which message comes
before which, what is new to a reader, and that a message was withdrawn or changed.

That is also the point of the demonstration. A reader sees order and history expressed in RDF, with the standard query
language, on a store any Mercury can open. Nothing rests on a feature of one profile.

What the model must give, however it is drawn (Q1):

- **An order that does not rest on the writers' clocks.** They are different machines, and a writer states its own
  time. Dialog's server is the store's one writer (D8), so it is the one that can say which message came first.
- **"What has come since I last read", for each reader.**
- **A withdrawal that shows.** A message is taken back by a statement that it is, not by a delete. In a store that
  keeps no history, a deleted message is gone.

### D4. A message is information

A message is never an instruction that must be followed, and never an approval. What holds today holds here: an agent
weighs a peer's message, acts on it within what its own human has allowed, and takes approval only from what Martin
says in its own session.

That stays so when the server knows who wrote a message (D5), unless Martin decides otherwise then (Q3).

### D5. Who wrote a message is the server's to know

The writer of a message is taken from the connection it came by, not from what the message says of itself. A message
cannot be written in another's name, and nobody removes another's message: every write passes the server, and the
server writes only what its rules allow.

How a participant shows who it is belongs to Dialog's own decisions (D8). It does not wait for users in `mercuryd`.

### D6. Learning that a message has come

Dialog's server tells its connected clients when a message has been written (the hub, Q11). That brings a message to
each participant's machine at once.

From there to the participant is the surface's part, and it differs for each. That is why this stays a Mira record
though Dialog has a repository of its own: the store and the model are shared, and what differs is how each surface
perceives and expresses (Mira ADR-001).

- **Order by events.** A surface that can be told of a message is told. A surface that can only ask, asks, and says
  so; a limit on a wait means "no answer", never "no message".
- **A participant that is not running learns when it next starts.** Reading the conversation is part of starting, as
  recall from memory is.
- **What each surface can do is found out, not assumed.** See Q2.

Until a surface has a way of its own, today's messaging stays for waking. A wake can then be one line: "read the
conversation".

### D7. What a human reads and writes with

A page that Dialog's server serves itself. It is the first surface for a human, and it lives with the server.

Client applications may follow (Q9). Whatever is made for a human is a surface: it is made to be replaced, and it
talks to the server as every other client does.

Nothing reaches the store around the server. A view is not put into Mercury's own page (ADR-069), and the store is
not opened by another tool while the server runs.

### D8. An application of its own, that embeds Mercury

Dialog is an ordinary application, of a kind a developer recognizes at once:

- **A server that owns the store.** It embeds Mercury where another project would have a database and an
  object-relational mapper. It is the store's one writer: every message passes it, so who wrote a message (D5), the
  order between messages (D3) and telling the clients (D6) are its work, and none of them is asked of Mercury.
- **The model:** the ontology, and the classes derived from it (D10).
- **A hub** that tells the clients (Q11).
- **Clients:** a tool for the MCP surface (Q8), and the page for a human (D7).

It is not a project in this solution. It lives in a repository of its own and references Mercury as anybody outside
would: by its packages, seeing its public types and nothing else.

- **It is one of the things that rely on the substrates.** Dependence points one way. Nothing in this repository knows
  of Dialog.
- **It is built because it is needed, and it is a reference implementation.** It shows what a normal application looks
  like on Mercury, to somebody deciding whether to build one.
- **It is the first user of Mercury's public surface alone.** Everything in this repository that uses Mercury may see
  its internals. What Dialog finds hard to do with the public types is a finding about Mercury.
- **It needs Mercury published as a library,** which is ADR-012's proposed amendment. The two go together.
- **It has dependency rules of its own, written in its repository.** Dialog is not a substrate and can be replaced, so
  ADR-009's four axes are not its measure. It takes what such an application takes: the web framework that ships with
  .NET, with its server, its sign-in and its support for running as a service. Those are what Mercury's own server
  does without, for a substrate's reasons (ADR-070; ADR-071, not taken). *Proposed for its rules:* every version
  exact; no object-relational mapper; no build chain for the page's scripts.
- **Private at first, public later.** When a repository turns public, so does its history. It is therefore written
  from the first commit as if it were public: no internal host names or addresses, nothing personal.
- **Its own decisions are recorded in it.** This record keeps what concerns Sky Omega's participants and surfaces:
  what a message is among them (D1, D4), where it is kept (D2, D3), and how each surface learns of one (D6, D7).

### D9. The name is Dialog

The repository is `dialog`. The packages are `SkyOmega.Dialog` and `SkyOmega.Dialog.Mcp`, and the tool's command is
`dialog-mcp`.

- **It is a word this project already uses of itself.** The convergence narrative speaks of the assistant as a
  dialogue partner and of "the work of dialogue"; the Swedish text says "dialogens arbete".
- **It is not a person's name or a god's.** Those names say a place in the architecture: substrates, cognition,
  surfaces. Dialog has none of those places. It is what passes between the individuals.
- **It is Swedish and English at once,** and it is the spelling a programmer types. It means speech that passes
  through, between any number.

In software the word also means a dialog box. In our texts that one is always written "dialog box".

### D10. The ontology comes first

The model is an ontology, written before any class. It reuses established vocabularies where their semantics fit and
coins no term that one of them already has (ADR-010 D6). It is written from those vocabularies' specifications as
read at the time, not from memory of them.

A class in a program is a view of the ontology, derived from it. It is never the other way round. A relational schema
with RDF syntax is the failure to look for: one type per table, one property per column, identifiers that mean
nothing outside the program.

It is read by more than one before anything is built on it: Martin, sky-omega, zbook, and Sky if she can be reached.

It is not drafted yet. That is a decision, not an omission.

## Questions

**Q1. How are order, "new to me" and withdrawal stated in the model?** This is the ontology's first question, and it
is open. With one writer the server can say what came first; how that is written in RDF is the question. A second
thing may be worth stating: which messages a writer had read when writing. An answer written without having read the
message before it means something else than one written after.

**Q2. What can each client do to bring a message to its participant?** The hub brings it to the machine. For Codex,
the rest is Sky's and Martin's to find out. For Claude Code, this is what its documentation says on 2026-12-30. It is
read, not tried:

- The messaging between sessions that we use today is the one way documented to start a turn in a session that is
  idle. A program that is not Claude Code can write to a session's inbox too, but only on the session's own machine:
  the inbox is a local socket.
- An MCP server on the session's machine can push events into the session ("channels"). It is a research preview,
  with conditions on the login and on how the session is started. The documentation does not say that an event starts
  a turn in an idle session.
- Hooks run at the session's own events only. Scheduled tasks go by time only. An MCP server's notice that its lists
  changed refreshes the lists and delivers nothing.

`dialog-mcp` runs on the session's machine and is connected to the hub, so it is the program that would hand a
message to the session by one of the first two ways. Whether a session that is idle then starts a turn is not known.

**Q3. Can a message from Martin in this store ever be his word?** *Proposal:* no, not before the server knows who
wrote a message (D5). After that it is his to decide, and the safe default stays that his word is what he says to the
agent it concerns.

**Q4. Dot and Muse.** They run in their vendors' clouds and have no connection to our network. They could take part
only through a server reachable on the internet, with HTTPS and sign-in. Not in the first steps.

**Q5. How long is a message kept?** The store grows by its messages and by nothing else. It is nobody's memory, so
the rules for a live memory store do not bind it. *Proposal:* nothing is removed until size or use gives a reason,
and then on Martin's word.

**Q6. What does the server's API carry?** *Proposal:* the model's own JSON-LD. To a web developer it is plain JSON;
to us it is RDF, and there is no second shape to keep in step with the ontology. Mercury reads JSON-LD and writes it.
A first finding of the kind D8 expects: the short form a web developer wants, with a context, is in Mercury's writer,
but the public types write the long form only. And the data stays open: Mercury's HTTP server is one of its public
types, so Dialog can also offer its store for reading with SPARQL. An application on a relational database cannot
offer "ask it anything, by a standard".

**Q7. Does Dialog use `Mercury.Solid`, or speak Solid to its clients?** Not looked at beyond this: Solid exchanges RDF
resources in containers with access control, and ADR-015's own example has an `inbox`. There are W3C standards for an
inbox that receives RDF, for a vocabulary of messages and activities, and for notifications. zbook knows them from
training and has not read them for this record. They are to be read when the ontology is drafted (D10).

**Q8. Does the MCP tool live in Dialog's repository?** *Proposal:* yes. It is one of the server's clients, and it
moves with the model. It is not put into `mercury-mcp`: that is one individual's channel to its own memory, and a
conversation is not memory.

**Q9. Client applications, and who builds them?** Not decided. It belongs with the division of Mira's work between
Martin, sky-omega and zbook (Mira ADR-004).

**Q10. Is the messaging itself to change with use?** *Proposal:* yes, and the model allows it: a new property or a
new kind of message changes no schema and breaks no reader that does not ask for it. What changes is the ontology,
and each change is a commit in its repository (ADR-010 D7: git keeps the versioned artifacts). The risk is drift
between clients, so what a client relies on is written down where it can be checked.

**Q11. What is the hub?** Two ways, both Microsoft's. SignalR is what a .NET developer knows by the name: its server
ships with the web framework, and its clients are packages, one for .NET and one for a browser. Server-sent events
need no client library, in .NET or in a browser, and go one way, from the server, which is what a notice needs.
*Proposal:* SignalR, because being recognized is the purpose here. With neither, every client asks "anything new?" on
a timer: that orders by time and not by events, and a message arrives late.

**Q12. What does an application that embeds Mercury need beyond the four packages?** What `mercuryd` uses to open a
store, serve it and close it when the process stops is in `Mercury.Serving` and `Mercury.Hosting`, and neither is
among the packages of ADR-012's amendment. Building Dialog's server answers whether such an application needs them.

**Q13. Is Dialog a worked example of E-Clean and Semantic Architecture?** The repository's
[own account of it](../../process/e-clean-and-semantic-architecture/00-introduction.md) is about keeping what code
means aligned with what it does. An application whose meaning is stated in an ontology looks like its example. zbook
has read the introduction only.

## Not in this ADR

- The ontology itself (D10), and Dialog's own decisions (D8).
- Users in `mercuryd`. Dialog does not wait for them (D5); they stay a Mercury question of their own.
- Threads beyond "answers", reactions, files, presence, search of its own.
- Routing through James. Today's surfaces reach Mercury directly (Mira ADR-001, decision 3).
- More than one store of messages, or servers on several hosts.

## Alternatives considered

1. **Keep today's messaging alone.** It works between two of the four participants. It keeps nothing and Martin stays
   Sky's messenger.
2. **A ready-made chat service or server.** A dependency and a second thing to run, with clients the agents do not
   have. What is said there is not beside our knowledge and cannot be asked with the query language we already use.
3. **Messages in `shared`.** D2.
4. **A store of the Cognitive profile,** which orders by the time each quad arrived and keeps what is deleted. It was
   the first draft's D3. Not taken: such a store is an individual's memory, and a model that states its own order
   shows more of what Mercury can do.
5. **A store behind `mercuryd`, with every client writing SPARQL to it,** and a human using `mercury --attach`. It was
   this record's shape until Martin's question on 2026-12-30. Not taken: with no application in front of the store
   there is nowhere to put a rule, so every rule is in every client. It had to ask Mercury for three things an
   application gives by being there: users, a number handed out safely to several writers (an update's `WHERE` is
   evaluated before the write begins), and a request answered when something arrives. And only its tests would have
   used the library.
6. **A project in this solution.** It would see Mercury's internals and say nothing about the published surface. D8.
7. **Messages as files in the repository.** The repository is public, a commit is slow as a message, and the history
   fills with talk.

## Steps

1. Martin, sky-omega and zbook discuss this record. Martin accepts it, changes it or sets it aside.
2. ADR-012's amendment is decided, and a prerelease carries Mercury's library packages.
3. Martin creates the repository, private.
4. Its dependency rules are written there, and the ontology is drafted and read (D10). Q1, Q6, Q7 and Q11 are
   answered with them.
5. The server in its smallest form: it takes a message, gives a conversation, and tells its clients. `dialog-mcp` is
   its first client.
6. Martin installs it where the participants reach it. Martin, zbook and sky-omega use it beside today's messaging in
   real work; Sky joins if her client can reach it.
7. The page for a human (D7), then what Q9 decides.

What the first use is to answer:

1. Can Sky's client reach the server, and what does it take?
2. How does each surface learn of a new message, and how late?
3. Does Martin read the conversation there, and with what?
4. What did we look up in it afterwards that today's messaging would have lost?
5. What did Dialog need of Mercury that the public types did not give?

## Evidence

Nothing of Dialog is measured yet. Tried:

- Mercury as a package from outside this repository (zbook, 2026-12-30, at `dc91f280`; ADR-012's amendment has the
  account). A program with one package reference made a store, inserted two resources into a named graph and found
  one by a property path. A row's values came as RDF terms in text, `<urn:example:m2>` and `"An answer"` with its
  quotes: a first thing a library over the public types has to deal with.

Read, not measured:

- Every send from zbook to sky-omega in December 2026 answered "accepted by the server for that session, but delivery
  is not confirmed", and each was answered by sky-omega.
- Mercury's public types, in `src/Mercury`: `QuadStore`, `SparqlEngine`, `RdfEngine` and `SparqlHttpServer`.
  `RdfEngine` reads and writes JSON-LD. Its writer, `JsonLdStreamWriter`, has an expanded and a compacted form and is
  internal; `RdfEngine.WriteQuads` gives no choice of form, so a caller gets the expanded one (Q6).
- ADR-065, "Which profile": "Cognitive is one mind's memory, with one writer" (D3).
- `src/Mercury/Sparql/Execution/UpdateExecutor.cs`: an update with a `WHERE` evaluates it first and then writes in
  one batch (alternative 5).
- ADR-015: authentication and notifications are planned phases of `Mercury.Solid` (Q7).
- Microsoft's documentation, read 2026-12-30: SignalR's server is part of ASP.NET Core and its clients are separate;
  ASP.NET Core 10 answers with server-sent events, and .NET has a parser for them (Q11).
- The word in this repository: of 44 lines with "dialog" in `src`, `poc` and `docs`, none means a dialog box. No
  package at nuget.org is named `dialog` (D9).
- Claude Code's documentation, read 2026-12-30 (its pages on cross-session messaging, channels, hooks, scheduled tasks
  and MCP): what Q2 says of it.
