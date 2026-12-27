using System.Collections.Concurrent;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace LibFopSLop.Protocol.Http;

/// <summary>Why a server could not prove who it is.</summary>
public enum CertificateFault
{
    None,

    /// <summary>The certificate is good, but not at the date this computer has.</summary>
    Date,

    /// <summary>Somebody else answered: the sign-in page of a Wi-Fi, a filter, a virus scanner.</summary>
    Stranger,
}

/// <summary>
/// Remembers why a certificate was refused; .NET says it only in words. It decides nothing: only what has no error is accepted, as
/// without this callback.
/// </summary>
internal static class CertificateWatch
{
    private static readonly ConcurrentDictionary<string, CertificateFault> s_faults = new(StringComparer.OrdinalIgnoreCase);

    public static bool Check(object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        if (errors == SslPolicyErrors.None)
        {
            return true;
        }

        if (sender is SslStream { TargetHostName: { Length: > 0 } host })
        {
            s_faults[host] = Classify(errors, chain?.ChainStatus.Select(static status => status.Status) ?? []);
        }

        return false;
    }

    internal static CertificateFault Classify(SslPolicyErrors errors, IEnumerable<X509ChainStatusFlags> chain)
    {
        var faults = chain.Aggregate(X509ChainStatusFlags.NoError, static (all, one) => all | one);
        return errors == SslPolicyErrors.RemoteCertificateChainErrors && faults == X509ChainStatusFlags.NotTimeValid
            ? CertificateFault.Date
            : CertificateFault.Stranger;
    }

    /// <summary>The fault of the last refused certificate of a host, once.</summary>
    public static CertificateFault Take(string? host) => host is not null && s_faults.TryRemove(host, out var fault) ? fault : CertificateFault.None;
}
