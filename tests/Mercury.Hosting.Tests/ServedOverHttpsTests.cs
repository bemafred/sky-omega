// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using SkyOmega.Mercury.Serving;
using SkyOmega.Mercury.Tests.Fixtures;
using Xunit;

namespace SkyOmega.Mercury.Hosting.Tests;

/// <summary>
/// Each tool that serves HTTP, run as a process with <c>--certificate</c> and <c>--certificate-key</c> (ADR-070 D9):
/// it serves HTTPS and no HTTP, says what its certificate is for, and with files that cannot serve HTTPS it starts
/// nothing. The client trusts the test's own authority and nothing else.
/// </summary>
public sealed class ServedOverHttpsTests : IDisposable
{
    private readonly ServedStoresDirectory _dir = new();
    private readonly TestAuthority _authority = new(["localhost", "demo.example.org"],
        until: new DateTimeOffset(2099, 12, 31, 0, 0, 0, TimeSpan.Zero));
    private readonly IReadOnlyDictionary<string, string> _environment;
    private readonly string _store;

    public ServedOverHttpsTests()
    {
        _store = Path.Combine(_dir.FullPath, $"s{Guid.NewGuid():N}"[..9]);
        // A process the test kills leaves the runtime's diagnostic socket in its temporary directory: the test's own,
        // deleted with it.
        _environment = new Dictionary<string, string>
        {
            ["TMPDIR"] = Directory.CreateDirectory(Path.Combine(_dir.FullPath, "tmp")).FullName,
        };
    }

    public void Dispose()
    {
        _authority.Dispose();
        _dir.Dispose();
    }

    private string[] WithTheCertificate => ["--certificate", _authority.CertificateFile, "--certificate-key", _authority.KeyFile];

    private const string Ask = "sparql?query=ASK%20%7B%7D";

    [Fact]
    public async Task Mercuryd_ServesHttpsAlone_AndSaysWhatItsCertificateIsFor()
    {
        var ct = TestContext.Current.CancellationToken;
        var (mercuryd, port) = await Mercuryd.Serve(_environment, ["-d", _store, .. WithTheCertificate], ct);
        using var _ = mercuryd;
        using var https = _authority.Client();
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

        var answer = await https.GetStringAsync($"https://localhost:{port}/{Ask}", ct);
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => http.GetStringAsync($"http://localhost:{port}/{Ask}", ct));

        Assert.Contains("true", answer);
        Assert.Contains($"  HTTP: https://localhost:{port}/sparql", mercuryd.Errors);
        Assert.Contains("  Certificate: localhost, demo.example.org, until 2099-12-31", mercuryd.Errors);
        Assert.DoesNotContain("Warning", mercuryd.Errors);
    }

    public static TheoryData<string, string> FilesThatCannotServe => new()
    {
        { "the certificate's file is not there", "Error: The certificate file {0} cannot be read: " },
        { "the key is given and the certificate is not", "Error: --certificate and --certificate-key go together: the certificate's file, and its key's." },
        { "the key is another certificate's", "Error: The key in {1} is not the key of the certificate in {2}." },
    };

    [Theory]
    [MemberData(nameof(FilesThatCannotServe))]
    public async Task Mercuryd_WithFilesThatCannotServeHttps_SaysWhy_Exits1_AndHasOpenedNoStore(string what, string said)
    {
        var ct = TestContext.Current.CancellationToken;
        var none = Path.Combine(_authority.Directory, "none.pem");
        var anothers = Path.Combine(_authority.Directory, "anothers-key.pem");
        using (var key = ECDsa.Create(ECCurve.NamedCurves.nistP256))
            File.WriteAllText(anothers, key.ExportPkcs8PrivateKeyPem());
        string[] files = what switch
        {
            "the certificate's file is not there" => ["--certificate", none, "--certificate-key", _authority.KeyFile],
            "the key is given and the certificate is not" => ["--certificate-key", _authority.KeyFile],
            _ => ["--certificate", _authority.CertificateFile, "--certificate-key", anothers],
        };

        using var mercuryd = Mercuryd.Start(_environment, ["-d", _store, "-p", "0", .. files]);

        Assert.Equal(1, await mercuryd.Ended(ct));
        Assert.Contains(string.Format(CultureInfo.InvariantCulture, said, none, anothers, _authority.CertificateFile), mercuryd.Errors);
        // Nothing was started: a store that was never opened was never made
        Assert.False(Directory.Exists(_store));
    }

    [Fact]
    public async Task Mercuryd_WithACertificatePastItsLastDay_Serves_AndItsStartAndItsLogSayWhyClientsRefuseIt()
    {
        var ct = TestContext.Current.CancellationToken;
        using var past = new TestAuthority(["localhost"],
            from: new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero), until: new DateTimeOffset(2025, 4, 1, 0, 0, 0, TimeSpan.Zero));
        var (mercuryd, port) = await Mercuryd.Serve(_environment,
            ["-d", _store, "--certificate", past.CertificateFile, "--certificate-key", past.KeyFile], ct);
        using var _ = mercuryd;
        using var trusting = past.Client();
        using var takingAny = past.Client(whateverTheCertificate: true);

        await Assert.ThrowsAnyAsync<HttpRequestException>(() => trusting.GetStringAsync($"https://localhost:{port}/{Ask}", ct));
        var served = await takingAny.GetStringAsync($"https://localhost:{port}/{Ask}", ct);

        const string why = "The certificate's last day was 2025-04-01: clients refuse it. Give the endpoint a renewed one, and restart.";
        Assert.Contains("true", served);
        Assert.Contains($"  Warning: {why}", mercuryd.Errors);
        using var log = new StreamReader(new FileStream(StoreSession.LogPathFor(_store), FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        Assert.Contains($" WRN {why}", await log.ReadToEndAsync(ct));
    }

    [Fact]
    public async Task Mercuryd_ThatCannotListen_NamesItsAddressAsTheHttpsAddressItIs()
    {
        var ct = TestContext.Current.CancellationToken;
        // A socket holds the port from when the system names it, on one of localhost's addresses
        using var holder = new TcpListener(IPAddress.Loopback, 0);
        holder.Start();
        var port = ((IPEndPoint)holder.LocalEndpoint).Port;

        using var mercuryd = Mercuryd.Start(_environment, ["-d", _store, "-p", port.ToString(CultureInfo.InvariantCulture), .. WithTheCertificate]);

        Assert.Equal(1, await mercuryd.Ended(ct));
        Assert.Contains($"Error: The HTTP endpoint cannot listen on https://localhost:{port}/sparql: The port is in use.", mercuryd.Errors);
    }

    [Fact]
    public async Task Mercuryd_RefusesTls10AndTls11_AlsoWhereTheSystemServesThem_AndServesTls12()
    {
        var ct = TestContext.Current.CancellationToken;
        // The system serves the two withdrawn versions: macOS and Windows as they are, and Linux with this OpenSSL
        // configuration, which mercuryd is started under. The other two do not read it.
        var relaxed = Path.Combine(_dir.FullPath, "openssl.cnf");
        await File.WriteAllTextAsync(relaxed, """
            openssl_conf = all
            [all]
            ssl_conf = tls
            [tls]
            system_default = relaxed
            [relaxed]
            MinProtocol = TLSv1
            CipherString = ALL:@SECLEVEL=0
            """, ct);
        var environment = new Dictionary<string, string>(_environment) { ["OPENSSL_CONF"] = relaxed };
        var (mercuryd, port) = await Mercuryd.Serve(environment, ["-d", _store, .. WithTheCertificate], ct);
        using var _ = mercuryd;

        // A handshake's first message, written here byte by byte, so that no client library's own choice of versions
        // stands between the question and the answer. On the wire TLS 1.0 is version 3.1, TLS 1.1 is 3.2, TLS 1.2 is 3.3.
        var answers = new List<string>();
        foreach (var version in new byte[] { 1, 2, 3 })
        {
            byte[] hello =
            [
                0x16, 0x03, 0x01, 0x00, 0x51,                               // a handshake record of 81 bytes
                0x01, 0x00, 0x00, 0x4D,                                     // ClientHello, 77 bytes
                0x03, version,                                              // the newest version the client speaks
                0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,             // its random number, 32 bytes
                0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
                0x00,                                                       // no session
                0x00, 0x08,                                                 // four cipher suites, for an elliptic-curve certificate:
                0xC0, 0x2B, 0xC0, 0x2C,                                     //   AES-GCM, which TLS 1.2 has
                0xC0, 0x0A, 0xC0, 0x09,                                     //   AES-CBC with SHA-1, which the older versions have
                0x01, 0x00,                                                 // no compression
                0x00, 0x1C,                                                 // extensions, 28 bytes
                0x00, 0x0A, 0x00, 0x06, 0x00, 0x04, 0x00, 0x17, 0x00, 0x18, //   curves P-256 and P-384
                0x00, 0x0B, 0x00, 0x02, 0x01, 0x00,                         //   points uncompressed
                0x00, 0x0D, 0x00, 0x08, 0x00, 0x06,                         //   signatures: ECDSA with SHA-256,
                0x04, 0x03, 0x05, 0x03, 0x02, 0x03,                         //   with SHA-384 and with SHA-1
            ];
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port, ct);
            var stream = client.GetStream();
            await stream.WriteAsync(hello, ct);

            // The answer is a ServerHello, whose version is its tenth and eleventh byte, or an alert of seven bytes,
            // after which the server closes
            var answer = new byte[11];
            var read = 0;
            while (read < answer.Length)
            {
                var more = await stream.ReadAsync(answer.AsMemory(read), ct).AsTask().WaitAsync(TimeSpan.FromSeconds(30), ct);
                if (more == 0)
                    break;
                read += more;
            }
            answers.Add(answer[0] switch
            {
                0x16 when read == 11 && answer[5] == 0x02 => $"ServerHello {answer[9]}.{answer[10]}",
                0x15 when read == 7 => $"alert {answer[6]}",
                _ => Convert.ToHexString(answer, 0, read),
            });
        }

        // Alert 70 is protocol_version: the server speaks no version the client does
        Assert.Equal(["alert 70", "alert 70", "ServerHello 3.3"], answers);
    }

    [Fact]
    public async Task MercuryMcp_ServesHttpsAlone_AndSaysWhatItsCertificateIsFor()
    {
        var ct = TestContext.Current.CancellationToken;
        var (server, port) = await MercuryMcp.Serve(_environment, ["-d", _store, .. WithTheCertificate], ct);
        using var _ = server;
        using var https = _authority.Client();
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

        var answer = await https.GetStringAsync($"https://localhost:{port}/{Ask}", ct);
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => http.GetStringAsync($"http://localhost:{port}/{Ask}", ct));

        Assert.Contains("true", answer);
        Assert.Contains($"  HTTP: https://localhost:{port}/sparql", server.Errors);
        Assert.Contains("  Certificate: localhost, demo.example.org, until 2099-12-31", server.Errors);
    }

    [Fact]
    public async Task MercuryMcp_WithFilesThatCannotServeHttps_SaysWhy_Exits1_AndHasOpenedNoStore()
    {
        var ct = TestContext.Current.CancellationToken;

        using var server = MercuryMcp.Start(_environment, "-d", _store, "-p", "0", "--certificate", _authority.CertificateFile);

        Assert.Equal(1, await server.Ended(ct));
        Assert.Contains("Error: --certificate and --certificate-key go together: the certificate's file, and its key's.", server.Errors);
        Assert.False(Directory.Exists(_store));
    }

    [Fact]
    public async Task Mercury_ServesHttpsAlone_AndSaysWhatItsCertificateIsFor()
    {
        var ct = TestContext.Current.CancellationToken;
        using var mercury = await MercuryCli.ServeOverHttp(_environment, ["-d", _store, .. WithTheCertificate], ct);
        // "HTTP endpoint: https://localhost:43121/sparql"
        var said = mercury.Output.Split('\n').First(line => line.StartsWith("HTTP endpoint: ", StringComparison.Ordinal)).Trim();
        var port = int.Parse(said[(said.LastIndexOf(':') + 1)..said.LastIndexOf('/')], CultureInfo.InvariantCulture);
        using var https = _authority.Client();
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

        var answer = await https.GetStringAsync($"https://localhost:{port}/{Ask}", ct);
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => http.GetStringAsync($"http://localhost:{port}/{Ask}", ct));
        mercury.EndInput();

        Assert.Equal(0, await mercury.Ended(ct));
        Assert.Contains("true", answer);
        Assert.Equal($"HTTP endpoint: https://localhost:{port}/sparql", said);
        Assert.Contains("Certificate: localhost, demo.example.org, until 2099-12-31", mercury.Output);
    }

    [Fact]
    public async Task Mercury_WithACertificatePastItsLastDay_Serves_AndSaysWhyClientsRefuseIt()
    {
        var ct = TestContext.Current.CancellationToken;
        using var past = new TestAuthority(["localhost"],
            from: new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero), until: new DateTimeOffset(2025, 4, 1, 0, 0, 0, TimeSpan.Zero));
        using var mercury = await MercuryCli.ServeOverHttp(_environment,
            ["-d", _store, "--certificate", past.CertificateFile, "--certificate-key", past.KeyFile], ct);
        var said = mercury.Output.Split('\n').First(line => line.StartsWith("HTTP endpoint: ", StringComparison.Ordinal)).Trim();
        using var takingAny = past.Client(whateverTheCertificate: true);

        var served = await takingAny.GetStringAsync($"{said["HTTP endpoint: ".Length..]}?query=ASK%20%7B%7D", ct);
        mercury.EndInput();

        Assert.Equal(0, await mercury.Ended(ct));
        Assert.Contains("true", served);
        Assert.Contains("Warning: The certificate's last day was 2025-04-01: clients refuse it. Give the endpoint a renewed one, and restart.",
            mercury.Output);
    }

    [Fact]
    public async Task Mercury_WithFilesThatCannotServeHttps_SaysWhy_Exits1_AndHasOpenedNoStore()
    {
        var ct = TestContext.Current.CancellationToken;
        var none = Path.Combine(_authority.Directory, "none.pem");

        using var mercury = MercuryCli.Start(_environment, "-d", _store, "-p", "0", "--certificate", _authority.CertificateFile,
            "--certificate-key", none);

        Assert.Equal(1, await mercury.Ended(ct));
        Assert.Contains($"Error: The certificate's key file {none} cannot be read: ", mercury.Errors);
        Assert.False(Directory.Exists(_store));
    }
}
