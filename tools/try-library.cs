#!/usr/bin/env -S dotnet
#:property TargetFramework=net10.0
//
// Tries the library packages, before a release is published (ADR-012, A4):
//   - Canyala.Mercury needs Canyala.Mercury.Abstractions, in exactly its own version, and nothing else (A2). The build
//     puts the exact version there by way of a target that is NuGet's own, so it is read here from the package;
//   - each package has the help texts an editor shows, with one of a member a program uses;
//   - a program with one reference to Canyala.Mercury builds and runs. It is the example in the package's own readme;
//   - another process then reads from the store what that program wrote.
//
// The program is in a directory of its own outside the repository, so it follows none of the repository's build rules.
// Canyala's packages come from the given directory alone. Anything else comes from nuget.org: an SDK 11 without
// .NET 10's reference assemblies gets them there.
//
// Usage: dotnet run tools/try-library.cs <the packages' directory> <the libraries' version>
// Exit codes: 0 all of it works; 1 something does not, and the last line says what.

using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Xml.Linq;

var (packages, version) = (Path.GetFullPath(args[0]), args[1]);
Console.WriteLine($"Canyala.Mercury {version} in {packages}, on {RuntimeInformation.RuntimeIdentifier}");

var outside = Directory.CreateTempSubdirectory("try-library-").FullName;
try
{
    Expect("Canyala.Mercury.Abstractions needs", "", Needs("Canyala.Mercury.Abstractions"));
    Expect("Canyala.Mercury needs", $"Canyala.Mercury.Abstractions [{version}]", Needs("Canyala.Mercury"));

    Expect("SparqlEngine.Query is explained", "True", $"{Explains("Canyala.Mercury", "M:Canyala.Mercury.SparqlEngine.Query(")}");
    Expect("QueryResult.Rows is explained", "True", $"{Explains("Canyala.Mercury.Abstractions", "P:Canyala.Mercury.Abstractions.QueryResult.Rows")}");

    Write("outside.csproj", $"""
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <OutputType>Exe</OutputType>
            <TargetFramework>net10.0</TargetFramework>
            <ImplicitUsings>enable</ImplicitUsings>
            <Nullable>enable</Nullable>
          </PropertyGroup>
          <ItemGroup>
            <PackageReference Include="Canyala.Mercury" Version="{version}" />
          </ItemGroup>
        </Project>
        """);
    Write("nuget.config", $"""
        <configuration>
          <config><add key="globalPackagesFolder" value="fetched" /></config>
          <packageSources>
            <clear />
            <add key="here" value="{packages}" />
            <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
          </packageSources>
          <packageSourceMapping>
            <packageSource key="here"><package pattern="Canyala.*" /></packageSource>
            <packageSource key="nuget.org"><package pattern="*" /></packageSource>
          </packageSourceMapping>
        </configuration>
        """);

    var readme = Text("Canyala.Mercury", "README.md").ReplaceLineEndings("\n").Split("```csharp\n");
    Expect("examples in the readme", "1", $"{readme.Length - 1}");
    Write("Program.cs", readme[1].Split("```")[0]);
    Expect("the readme's example says", "\"Bob\"", await Run());

    Write("Program.cs", """
        using Canyala.Mercury;
        using Canyala.Mercury.Storage;

        using var store = new QuadStore("my-store");
        var answer = SparqlEngine.Query(store, "SELECT ?who WHERE { <http://example.org/alice> <http://example.org/knows> ?who }");
        Console.WriteLine(answer.Success ? string.Join(' ', answer.Rows!.Select(row => row["who"])) : answer.ErrorMessage);
        """);
    Expect("another process reads in the store", "<http://example.org/bob>", await Run());
}
catch (Exception failure)
{
    Console.WriteLine($"FAILED: {failure.Message}");
    return 1;
}
finally
{
    Directory.Delete(outside, recursive: true);
}

Console.WriteLine("The library works.");
return 0;

void Write(string file, string text) => File.WriteAllText(Path.Combine(outside, file), text);

// What a file in the package says.
string Text(string package, string file)
{
    using var archive = ZipFile.OpenRead(Path.Combine(packages, $"{package}.{version}.nupkg"));
    var entry = archive.GetEntry(file) ?? throw new InvalidOperationException($"{package} has no {file}");
    using var reader = new StreamReader(entry.Open());
    return reader.ReadToEnd();
}

string Needs(string package) =>
    string.Join(' ', from element in XDocument.Parse(Text(package, $"{package}.nuspec")).Descendants()
                     where element.Name.LocalName == "dependency"
                     select $"{(string?)element.Attribute("id")} {(string?)element.Attribute("version")}");

bool Explains(string package, string member) =>
    XDocument.Parse(Text(package, $"lib/net10.0/{package}.xml")).Descendants("member")
        .Any(element => ((string?)element.Attribute("name"))!.StartsWith(member) && element.Element("summary") is { Value.Length: > 0 });

// Builds the program outside, runs it, and gives what it says.
async Task<string> Run()
{
    await Said("dotnet", "build", "-v", "quiet", "-nologo");
    return await Said("dotnet", "exec", Path.Combine("bin", "Debug", "net10.0", "outside.dll"));
}

async Task<string> Said(params string[] command)
{
    var start = new ProcessStartInfo(command[0], command[1..])
    {
        WorkingDirectory = outside,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
    };
    using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(5));
    using var process = Process.Start(start)!;
    var (output, errors) = (process.StandardOutput.ReadToEndAsync(limit.Token), process.StandardError.ReadToEndAsync(limit.Token));
    await process.WaitForExitAsync(limit.Token);
    return process.ExitCode == 0
        ? (await output).Trim()
        : throw new InvalidOperationException($"{string.Join(' ', command)} ended with {process.ExitCode}: {await output}{await errors}");
}

static void Expect(string what, string expected, string actual)
{
    Console.WriteLine($"  {what}: {actual}");
    if (actual != expected)
        throw new InvalidOperationException($"{what}: expected '{expected}', got '{actual}'");
}
