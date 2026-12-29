// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SkyOmega.Mercury.Hosting;

/// <summary>
/// IIS's module for ASP.NET Core, as the process it started sees it (ADR-069 D7): what it gives the process in its
/// environment, and what it adds to every request it passes on.
/// </summary>
/// <remarks>
/// <para>
/// Measured on Windows 11 with the module's version 20.0.26324.16, 2026-12-29. The module starts the process with a
/// port in <c>ASPNETCORE_PORT</c> and a token in <c>ASPNETCORE_TOKEN</c>, connects to 127.0.0.1 at that port, and adds
/// the token to each request as the header <c>MS-ASPNETCORE-TOKEN</c>. It does not put the port in the arguments:
/// <c>%ASPNETCORE_PORT%</c> there is passed as written.
/// </para>
/// <para>
/// With Windows login on in IIS, the module also gives the process a handle to the user's login with each request,
/// its value in hexadecimal in the header <c>MS-ASPNETCORE-WINAUTHTOKEN</c>, unless the site says
/// <c>forwardWindowsAuthToken="false"</c>. The handle is the process's from then on, and nothing closes it but the
/// process: mercuryd held one more for each request, 400 after 400 requests.
/// </para>
/// </remarks>
public sealed class IisModule
{
    /// <summary>The variable the module gives the port in.</summary>
    public const string PortVariable = "ASPNETCORE_PORT";

    /// <summary>The variable the module gives its token in.</summary>
    public const string TokenVariable = "ASPNETCORE_TOKEN";

    private readonly byte[] _token;

    /// <summary>The module that gave <paramref name="token"/> in <see cref="TokenVariable"/>.</summary>
    public IisModule(string token) => _token = Encoding.UTF8.GetBytes(token);

    /// <summary>
    /// Whether the module passed a request on, told by the request's headers: <paramref name="header"/> gives a
    /// header's value by its name, null when the request has none. The login handle of a request it did pass on is
    /// closed here: mercuryd does not read who the user is.
    /// </summary>
    public bool PassedOn(Func<string, string?> header)
    {
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(header("MS-ASPNETCORE-TOKEN") ?? ""), _token))
            return false;

        // Only of a request that carries the token: the module takes a client's own MS-ASPNETCORE headers out of
        // what it passes on, so this value is the module's, and a request that came past it is never believed.
        if (OperatingSystem.IsWindows()
            && nint.TryParse(header("MS-ASPNETCORE-WINAUTHTOKEN"), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var login))
            new SafeAccessTokenHandle(login).Dispose();
        return true;
    }
}
