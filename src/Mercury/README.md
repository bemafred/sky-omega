# Mercury

A knowledge store inside your .NET program: facts on disk, asked with SPARQL. No server to run, and no other packages
than Mercury's own two.

- **RDF and SPARQL 1.1.** Queries and updates, named graphs, property paths, `SERVICE`, and text search.
- **It remembers when.** Each fact has the time it was memorized and the time it was forgotten, and both can be asked
  about. If you don't need that, choose another profile: `Graph`, `Reference` or `Minimal`.
- **What is committed is kept,** also when the process is killed.
- **Reads and writes** Turtle, TriG, N-Triples, N-Quads, RDF/XML and JSON-LD.
- **Serves, if you want it to.** `SparqlHttpServer` is a SPARQL endpoint over HTTP or HTTPS, in your own process.

It needs .NET 10 or later, and runs on Linux, macOS and Windows.

## Use

```csharp
using Canyala.Mercury;
using Canyala.Mercury.Storage;

using var store = new QuadStore("my-store");   // a directory, made if it is not there

var written = SparqlEngine.Update(store, """
    PREFIX : <http://example.org/>
    INSERT DATA { :alice :knows :bob . :bob :name "Bob" }
    """);
if (!written.Success) throw new InvalidOperationException(written.ErrorMessage);

var answer = SparqlEngine.Query(store, """
    PREFIX : <http://example.org/>
    SELECT ?name WHERE { :alice :knows ?friend . ?friend :name ?name }
    """);
if (!answer.Success) throw new InvalidOperationException(answer.ErrorMessage);

foreach (var row in answer.Rows!)
    Console.WriteLine(row["name"]);            // "Bob"
```

A store is held by one process at a time. Inside that process, any number of threads can read it at once.

## More

- [Embedding Mercury](https://github.com/canyala/sky-omega/blob/HEAD/docs/tutorials/embedding-mercury.md), a tutorial
- [Examples of every part of the API](https://github.com/canyala/sky-omega/blob/HEAD/docs/api/api-usage.md)
- [When a fact was memorized and forgotten](https://github.com/canyala/sky-omega/blob/HEAD/docs/tutorials/temporal-rdf.md)
- [The command-line tool, the server and the memory for AI assistants](https://github.com/canyala/sky-omega), all built
  on this library

MIT licence. Made by Canyala.
