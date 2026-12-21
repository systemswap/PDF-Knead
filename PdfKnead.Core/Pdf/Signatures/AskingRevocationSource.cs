using System.Security.Cryptography.X509Certificates;

namespace PdfKnead.Core.Pdf.Signatures;

/// <summary>A server a certificate names for its revocation status or for the certificate of its issuer.</summary>
/// <param name="Host">The name of the server (in its ASCII form, as really contacted).</param>
/// <param name="Certificates">The certificates that name it (their subjects' simple names); empty if none was announced.</param>
public sealed record RevocationServer(string Host, IReadOnlyList<string> Certificates);

/// <summary>
/// The servers the user allowed for the revocation status while the program runs: an action after the first does not ask about them
/// again. Nothing of it is stored; a refusal is not remembered, the next action asks again (docs/FEHLERGEDAECHTNIS.md,
/// No. 1434).
/// </summary>
public sealed class RevocationPermissions
{
    private readonly Lock _gate = new();
    private readonly HashSet<string> _allowed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether the user allowed a server earlier in this session.</summary>
    /// <param name="host">The name of the server in its ASCII form.</param>
    /// <returns>True if allowed.</returns>
    public bool Allows(string host)
    {
        lock (_gate) return _allowed.Contains(host);
    }

    /// <summary>Remembers servers the user allowed.</summary>
    /// <param name="hosts">The names of the servers in their ASCII form.</param>
    public void Allow(IEnumerable<string> hosts)
    {
        lock (_gate) _allowed.UnionWith(hosts);
    }
}

/// <summary>
/// The consent before revocation information is fetched: wrapped around the one place that goes to the network
/// (<see cref="IRevocationSource"/>), so every way that fetches — signing with long-term validation, an archive time stamp, any later
/// one — asks alike. The addresses come from certificates; those of a file somebody else signed lead wherever its author chose, and
/// a request tells that server who is looking at the file and when (RFC 2046, 5.2.3.6, asks the same of an agent that resolves
/// external references: describe the action and get permission first; docs/FEHLERGEDAECHTNIS.md, No. 1390).
/// <para>
/// Servers named by what the user chose for the action — the own certificate, the time-stamp service — are allowed with it
/// (<see cref="Announce"/> with <c>chosen</c>). For any other server the question comes before the first request, with all servers
/// known by then and the certificates that name them, and again when a later request goes to a server not yet asked about (the
/// certificate of an issuer, fetched on the way, can name new ones — no list is complete beforehand). A server that was refused
/// answers nothing: the status stays unknown, as with a server that cannot be reached. A server the user allowed in an earlier action of
/// the same session (<paramref name="session"/>) is allowed without a question.
/// </para>
/// </summary>
/// <param name="inner">Where the permitted requests go.</param>
/// <param name="ask">
/// Asks the user about servers (never empty; called from the thread that fetches): true to allow all of them, false to refuse them.
/// </param>
/// <param name="session">The servers allowed so far while the program runs, which an allowing answer adds to; null to ask in every action.</param>
public sealed class AskingRevocationSource(IRevocationSource inner, Func<IReadOnlyList<RevocationServer>, bool> ask,
    RevocationPermissions? session = null) : IRevocationSource
{
    private readonly Lock _gate = new();

    // decided servers: allowed with the action or by an answer (true), refused (false)
    private readonly Dictionary<string, bool> _decided = new(StringComparer.OrdinalIgnoreCase);

    // servers announced and not decided yet, in the order they were first named, with the certificates that name them
    private readonly List<(string Host, List<string> Certificates)> _open = [];

    /// <inheritdoc/>
    public void Announce(IReadOnlyList<X509Certificate2> certificates, bool chosen)
    {
        lock (_gate)
            foreach (var certificate in certificates)
            {
                var name = certificate.GetNameInfo(X509NameType.SimpleName, false) is { Length: > 0 } simple ? simple : certificate.Subject;
                foreach (var address in RevocationInfo.Servers(certificate))
                {
                    var host = address.IdnHost;
                    if (chosen)
                    {
                        // allowed with the action — but an answer the user gave about this server stands
                        if (_decided.TryAdd(host, true)) _open.RemoveAll(o => o.Host.Equals(host, StringComparison.OrdinalIgnoreCase));
                    }
                    else if (session?.Allows(host) == true) _decided.TryAdd(host, true);
                    else if (!_decided.ContainsKey(host))
                    {
                        var names = Open(host);
                        if (!names.Contains(name, StringComparer.Ordinal)) names.Add(name);
                    }
                }
            }
        inner.Announce(certificates, chosen);
    }

    /// <inheritdoc/>
    public byte[]? Ocsp(Uri responder, byte[] request, CancellationToken cancel = default) =>
        Permitted(responder) ? inner.Ocsp(responder, request, cancel) : null;

    /// <inheritdoc/>
    public byte[]? Crl(Uri address, CancellationToken cancel = default) => Permitted(address) ? inner.Crl(address, cancel) : null;

    /// <inheritdoc/>
    public byte[]? Issuer(Uri address, CancellationToken cancel = default) => Permitted(address) ? inner.Issuer(address, cancel) : null;

    private List<string> Open(string host)
    {
        foreach (var (known, names) in _open)
            if (known.Equals(host, StringComparison.OrdinalIgnoreCase)) return names;
        _open.Add((host, []));
        return _open[^1].Certificates;
    }

    /// <summary>Whether a request may go to the server of an address; asks about it and every other open server if it is not decided.</summary>
    private bool Permitted(Uri address)
    {
        lock (_gate)
        {
            var host = address.IdnHost;
            if (_decided.TryGetValue(host, out var known)) return known;
            if (session?.Allows(host) == true)
            {
                _decided[host] = true;
                _open.RemoveAll(o => o.Host.Equals(host, StringComparison.OrdinalIgnoreCase));
                return true;
            }
            Open(host);
            // servers allowed earlier in the session are not asked about again
            foreach (var (open, _) in _open.Where(o => session?.Allows(o.Host) == true).ToList())
            {
                _decided[open] = true;
                _open.RemoveAll(o => o.Host.Equals(open, StringComparison.OrdinalIgnoreCase));
            }
            var servers = _open.Select(o => new RevocationServer(o.Host, [.. o.Certificates])).ToList();
            var allowed = ask(servers);
            foreach (var server in servers) _decided[server.Host] = allowed;
            if (allowed) session?.Allow(servers.Select(s => s.Host));
            _open.Clear();
            return allowed;
        }
    }
}
