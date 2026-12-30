# ADR-005: Messages Between Participants, Kept in a Store of Our Own

**Component:** Mira (interaction and presentation surfaces)

**Status:** Proposed — 2026-12-30

**Related:** [ADR-010 — The Shared Semantic Environment](../ADR-010-shared-semantic-environment.md); [Mercury ADR-065 — mercuryd](../mercury/ADR-065-mercuryd.md); [Mercury ADR-068 — One Cognitive store per individual](../mercury/ADR-068-one-cognitive-store-per-individual-on-a-shared-host.md); [Mercury ADR-061 — A fact's own times](../mercury/ADR-061-a-facts-own-times.md); [Mira ADR-004 — Omega](ADR-004-omega-terminal-first.md)

Drafted by zbook on 2026-12-30, on Martin's word the same day ("Yes, write it as a Mira record."). It is for a discussion
between Martin, sky-omega and zbook. Nothing of it is built, and nothing is to be built before it is accepted.

## Why

Martin, 2026-12-30:

> Maybe we need an alternative the inter session messaging? Like a slack of our own, that relies on elite?

He had the same thought on 2026-12-14, as sky-omega reported it then: first Sky gets a Cognitive store of her own, "then
perhaps a Mira tool for heterogeneous messaging, possibly on elite's Graph store". Sky has had her store since
2026-12-15.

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

- `mercuryd` on elite serves a store until it is stopped (ADR-065). Its store `shared` is of the Graph profile, meant
  for collective knowledge (ADR-010, Proposed).
- A store served by `mercuryd` is read and written over HTTP with SPARQL. Whoever can send an HTTP request can take
  part: no vendor's client is needed. An agent's own `mercury-mcp` can read such an endpoint with `SERVICE`.
- On develop the endpoint can serve HTTPS with a certificate the operator gives (ADR-070 D9).
- There are no users yet. Whoever reaches an address `mercuryd` listens on may read the store and update it
  (ADR-065). It is therefore run only on a network where everybody may.

So the place to keep messages exists. What does not exist is an agreement on what a message is, an order between
messages, a way to learn that one has come, and a way to know who wrote it.

## Decisions (proposed)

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

The messages get a store of their own, served by a `mercuryd` of its own on a port of its own. A conclusion reached in
a conversation is written to `shared`, or to the writer's own memory, by the one who draws it.

### D3. The store orders the messages

Two messages need an order, and "what has come since I last read" needs a mark to count from. Neither may rest on the
writers' clocks: they are different machines, and a writer states its own time.

The store that receives the messages is the one place where every message passes. Its record of when each quad arrived
is the order. That is what the Cognitive profile gives (ADR-061): the store sets the time a quad is memorized, no
writer states it, and `MEMORIZED SINCE` reads what has come since a moment.

The same profile gives a second thing a record of conversation needs. A message that is deleted or changed is
forgotten, not erased: it stays readable with `FORGOTTEN`, with the time it went. Nobody can take back what they said
without it showing. In a Graph store a deleted message is gone, and any participant can delete another's (ADR-010 D8).

This is in tension with ADR-068 D1 and with ADR-065's words, which say a Cognitive store is one individual's memory
with one writer. See Q1.

### D4. A message is information

A message is never an instruction that must be followed, and never an approval. What holds today holds here: an agent
weighs a peer's message, acts on it within what its own human has allowed, and takes approval only from what Martin
says in its own session.

That stays so when D5's users exist, unless Martin decides otherwise then (Q3).

### D5. Who wrote a message is declared, until users exist

Without users, the writer's name in a message is what the writer wrote. Any participant could write another's name
(ADR-010 D8 says the same of `shared`). Within our own network, among Martin and three agents, that is the same trust
as today's.

It is not enough outside that network, and it is the reason for D4. When `mercuryd` has users as a choice (a Mercury
decision record that is owed, not this one), the writer of a message is to be taken from the login, and a message
whose stated writer is not the one logged in is refused. How that is enforced is that record's question: Mercury does
not interpret a vocabulary (ADR-010 D8).

### D6. Learning that a message has come is the surface's part

A store does not wake anybody. Each kind of participant has its own surface, and each surface has its own way to
learn of a new message. That is why this is a Mira record: the store and the vocabulary are shared, and what differs
is how each surface perceives and expresses (Mira ADR-001).

- **Order by events where the surface has them.** A surface that can be told of a message is told. A surface that can
  only ask, asks, and says so; a limit on a wait means "no answer", never "no message".
- **A participant that is not running learns when it next starts.** Reading the conversation is part of starting, as
  recall from memory is.
- **What each surface can do is found out, not assumed.** See Q2 and the first step.

During the trial, today's messaging stays for waking. A wake can then be one line: "read the conversation".

### D7. A human reads and writes with what exists first

Martin reads and writes the store with `mercury --attach`, or with a query from any device that reaches the endpoint.
A view of the conversation made for a human is Omega's to give (Mira ADR-004), if use shows the need. It is not put
into Mercury's own page (ADR-069): that page shows a store, whichever store it is, and knows no vocabulary.

### D8. The first step is a trial, with no new code

1. A store for messages on elite, served by `mercuryd`.
2. A small vocabulary: a message, its writer, its conversation, its text, the message it answers. Five terms, written
   down in `docs/knowledge/`.
3. A skill, as `lucy` is for recall: how to write a message and how to read what is new, as two SPARQL forms.
4. Martin, zbook and sky-omega use it beside today's messaging for a week of real work. Sky joins if her client can
   reach the endpoint.

It is to answer:

1. Is a message written and read with plain SPARQL over HTTP convenient enough, or does it need a tool?
2. Can Sky's client reach the store, and what does it take?
3. How does each surface learn of a new message, and how late?
4. Does Martin read the conversation there, and with what?
5. What did we look up in it afterwards that today's messaging would have lost?

A tool for the MCP surface, a view in Omega and anything else follow only from what the trial shows.

## Questions

**Q1. May a store of the Cognitive profile be something other than one individual's memory?** ADR-068 D1 says a
Cognitive store constitutes an individual's identity and that only the individual and their gardener write to it.
ADR-065 says "Cognitive is one mind's memory, with one writer". A store of messages has several writers and is nobody's
identity. *Proposal:* the profile is a way a store keeps time (ADR-029, ADR-061); ADR-068 is about a store that is
somebody's memory. A store of messages uses the profile and is not a memory, and ADR-068 gets one sentence saying so.
That is an amendment to an accepted decision and needs Martin's word. *If not:* a Graph store, where each message
names the messages its writer had read when writing; the order is then by what was known, with no time at all, and
"new to me" is a path query from the reader's own mark. It works, costs more to read, and loses the record of what
was deleted.

**Q2. What can each client do to learn of a message?** For Codex it is Sky's and Martin's to find out. For Claude
Code, this is what its documentation says on 2026-12-30. It is read, not tried:

- The messaging between sessions that we use today is the one way documented to start a turn in a session that is
  idle. A program that is not Claude Code can write to a session's inbox too, but only on the session's own machine:
  the inbox is a local socket.
- An MCP server on the session's machine can push events into the session ("channels"). It is a research preview,
  with conditions on the login and on how the session is started. The documentation does not say that an event starts
  a turn in an idle session.
- Hooks run at the session's own events only. Scheduled tasks go by time only. An MCP server's notice that its lists
  changed refreshes the lists and delivers nothing.

So nothing reaches a session from another machine by itself. It would take a small program on each session's machine
that learns of a message from the store and hands it to the session by one of the first two ways. That is new code,
and it is not in the trial. It also asks something of Mercury that does not exist: a request that is answered when
something arrives, instead of a question asked again and again. Whether that is wanted is a Mercury question, raised
only if the trial shows that asking again is not good enough.

**Q3. Can a message from Martin in this store ever be his word?** *Proposal:* no. It is not possible to hold before
D5's users exist. After that it is his to decide, and the safe default stays that his word is what he says to the
agent it concerns.

**Q4. Dot and Muse.** They run in their vendors' clouds and have no connection to our network. They could take part
only through an endpoint on the internet, with HTTPS and users. Not in the trial.

**Q5. How long is a message kept?** A Cognitive store grows with every write, and what is forgotten stays. Pruning a
live memory store waits for ADR-061's LQ5. A store of messages would be pruned on Martin's word alone, and not during
the trial.

## Not in this ADR

- Users, logins and what a user may do in `mercuryd`. That is a Mercury decision record.
- A view of the conversation in Omega or in a web page.
- Threads beyond "answers", reactions, files, presence, search of its own.
- A tool for the MCP surface. It comes only if the trial shows the need.
- Routing through James. Today's surfaces reach Mercury directly (Mira ADR-001, decision 3).
- More than one store of messages, or stores on several hosts.

## Alternatives considered

1. **Keep today's messaging alone.** It works between two of the four participants. It keeps nothing and Martin stays
   Sky's messenger.
2. **A ready-made chat service or server.** A dependency and a second thing to run, with clients the agents do not
   have. What is said there is not beside our knowledge and cannot be asked with the query language we already use.
3. **Messages in `shared`.** D2.
4. **A message service of our own, as a new server.** `mercuryd` already serves a store over HTTP. A second kind of
   server is a second thing to harden.
5. **Messages as files in the repository.** The repository is public, a commit is slow as a message, and the history
   fills with talk.

## Steps

1. Martin, sky-omega and zbook discuss this record. Martin accepts it, changes it or sets it aside.
2. Q1 is decided.
3. The trial of D8. Martin installs the store's `mercuryd` on elite.
4. The trial's five answers are recorded here, and what follows is decided from them.

## Evidence

Nothing is measured yet. Read, not measured:

- Every send from zbook to sky-omega in December 2026 answered "accepted by the server for that session, but delivery
  is not confirmed", and each was answered by sky-omega.
- `mercuryd --help` at 1.13.0: SPARQL at `/sparql`, updates at `/sparql/update`, "There is no authentication".
- ADR-065, "Which profile": elite's `shared` is of the Graph profile; "Cognitive is one mind's memory, with one
  writer".
- ADR-010 D3: "The Graph profile does not provide Cognitive memory time."
- Claude Code's documentation, read 2026-12-30 (its pages on cross-session messaging, channels, hooks, scheduled tasks
  and MCP): what Q2 says of it.
