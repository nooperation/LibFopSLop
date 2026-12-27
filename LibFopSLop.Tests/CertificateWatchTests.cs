using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests;

public sealed class CertificateWatchTests
{
    [Theory]
    [InlineData(SslPolicyErrors.RemoteCertificateChainErrors, X509ChainStatusFlags.NotTimeValid, CertificateFault.Date)]
    [InlineData(SslPolicyErrors.RemoteCertificateChainErrors, X509ChainStatusFlags.UntrustedRoot, CertificateFault.Stranger)]
    [InlineData(SslPolicyErrors.RemoteCertificateChainErrors, X509ChainStatusFlags.UntrustedRoot | X509ChainStatusFlags.NotTimeValid, CertificateFault.Stranger)]
    [InlineData(SslPolicyErrors.RemoteCertificateNameMismatch, X509ChainStatusFlags.NoError, CertificateFault.Stranger)]
    [InlineData(SslPolicyErrors.RemoteCertificateNameMismatch | SslPolicyErrors.RemoteCertificateChainErrors, X509ChainStatusFlags.NotTimeValid, CertificateFault.Stranger)]
    [InlineData(SslPolicyErrors.RemoteCertificateNotAvailable, X509ChainStatusFlags.NoError, CertificateFault.Stranger)]
    public void OnlyADateFaultAloneIsBlamedOnTheClock(SslPolicyErrors errors, X509ChainStatusFlags chain, CertificateFault expected)
    {
        Assert.Equal(expected, CertificateWatch.Classify(errors, [chain]));
    }

    /// <summary>A real handshake with a server on this computer whose certificate nobody vouches for.</summary>
    [Fact]
    public async Task AStrangersCertificateIsRefusedAndNoted()
    {
        var token = TestContext.Current.CancellationToken;
        using var key = RSA.Create(2048);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        var wanted = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        wanted.CertificateExtensions.Add(names.Build());
        using var fresh = wanted.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        using var certificate = X509CertificateLoader.LoadPkcs12(fresh.Export(X509ContentType.Pfx), null);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var received = 0;
        var server = Task.Run(async () =>
        {
            using var socket = await listener.AcceptTcpClientAsync(token);
            await using var tls = new SslStream(socket.GetStream());
            try
            {
                await tls.AuthenticateAsServerAsync(certificate);
                received = await tls.ReadAsync(new byte[1024], token);
            }
            catch (Exception exception) when (exception is IOException or System.Security.Authentication.AuthenticationException)
            {
                // The client hung up, as it should
            }
        }, token);

        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false, SslOptions = { RemoteCertificateValidationCallback = CertificateWatch.Check } });
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var failure = await Assert.ThrowsAsync<HttpRequestException>(() => client.PostAsync($"https://localhost:{port}/", new StringContent("secret"), token));
        await server;
        Assert.Equal(HttpRequestError.SecureConnectionError, failure.HttpRequestError);
        Assert.Equal(CertificateFault.Stranger, CertificateWatch.Take("localhost"));
        Assert.Equal(CertificateFault.None, CertificateWatch.Take("localhost"));
        Assert.Equal(0, received);
    }
}
