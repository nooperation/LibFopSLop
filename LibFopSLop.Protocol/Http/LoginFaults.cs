using System.Net;

namespace LibFopSLop.Protocol.Http;

/// <summary>Ways in which signing in can be made to fail for a test. The request is never sent, so the grid does not see it.</summary>
public enum LoginFault
{
    None,
    NoSuchAddress,
    Stranger,
    Date,
    Silence,
    Unavailable,
    Page,
}

public static class LoginFaults
{
    public static LoginFault Wanted { get; set; }

    internal static async Task<HttpResponseMessage?> AnswerAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (Wanted == LoginFault.None || request.RequestUri?.Host.StartsWith("login.", StringComparison.OrdinalIgnoreCase) != true)
        {
            return null;
        }

        switch (Wanted)
        {
            case LoginFault.NoSuchAddress:
                throw new HttpRequestException(HttpRequestError.NameResolutionError, "Pretended: no such host.");
            case LoginFault.Stranger or LoginFault.Date:
                throw new HttpRequestException(HttpRequestError.SecureConnectionError, "Pretended: certificate refused.")
                {
                    Data = { [nameof(CertificateFault)] = Wanted == LoginFault.Date ? CertificateFault.Date : CertificateFault.Stranger },
                };
            case LoginFault.Silence:
                await Task.Delay(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);
                throw new TaskCanceledException("Pretended: no answer in time.");
            case LoginFault.Unavailable:
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { RequestMessage = request, Content = new ByteArrayContent([]) };
            default:
                return new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = new StringContent("<html><body>Welcome to our Wi-Fi</body></html>") };
        }
    }
}
