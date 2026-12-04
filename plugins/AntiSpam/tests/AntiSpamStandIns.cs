using System.Collections.Concurrent;
using System.Net;

namespace AurorisNet.AppBlocks.Tests;

// The component's tests compile this file too, for the Anti-spam site.

/// <summary>Stands in for the outside world behind the real adapters: it answers with <see cref="Reply"/> and keeps what it was sent.</summary>
internal sealed class RecordingVerifier : HttpMessageHandler
{
    public sealed record Sent(HttpMethod Method, Uri Url, string Body);
    public ConcurrentQueue<Sent> Requests { get; } = new();
    public Func<HttpResponseMessage> Reply { get; set; } = () => new(HttpStatusCode.OK) { Content = new StringContent("""{"success":true}""") };
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests.Enqueue(new(request.Method, request.RequestUri!, await request.Content!.ReadAsStringAsync(ct)));
        return Reply();
    }
    protected override void Dispose(bool disposing) { /* The site's one instance outlives each client the factory builds around it. */ }
}

/// <summary>The keys Cloudflare, Google and hCaptcha publish for testing, which always give the same answer. Nothing here is a real secret.</summary>
internal static class AntiSpamRealKeys
{
    public static readonly IReadOnlyDictionary<string, (string SiteKey, string SecretKey, string Token)> Passing = new Dictionary<string, (string, string, string)> {
        ["turnstile"] = ("1x00000000000000000000AA", "1x0000000000000000000000000000000AA", "XXXX.DUMMY.TOKEN.XXXX"),
        ["recaptchaV2"] = ("6LeIxAcTAAAAAJcZVRqyHh71UMIEGNQ_MXjiZKhI", "6LeIxAcTAAAAAGG-vFI1TnRWxMZNFuojJ4WifJWe", "any-token-at-all"),
        ["hcaptcha"] = ("10000000-ffff-ffff-ffff-000000000001", "0x0000000000000000000000000000000000000000", "10000000-aaaa-bbbb-cccc-000000000001"),
    };
}
