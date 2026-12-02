using Halcyon.Core;

namespace Halcyon.Core.Tests;

public class SiteSecurityTests
{
    [Fact]
    public void ReadsTheCertificateFromChromiumsSecurityState()
    {
        const string json = """
            {"visibleSecurityState":{"securityState":"secure","securityStateIssueIds":[],
             "certificateSecurityState":{"protocol":"TLS 1.3","keyExchange":"","cipher":"AES_128_GCM","certificate":["MII..."],
               "subjectName":"example.com","issuer":"Example CA","validFrom":1700000000,"validTo":1800000000,
               "certificateHasWeakSignature":false,"certificateHasSha1Signature":false,"modernSSL":true,
               "obsoleteSslProtocol":false,"obsoleteSslKeyExchange":false,"obsoleteSslCipher":false,"obsoleteSslSignature":false}}}
            """;
        var s = SecurityDetails.Parse(json)!;
        Assert.Equal("secure", s.State);
        Assert.Equal("example.com", s.Subject);
        Assert.Equal("Example CA", s.Issuer);
        Assert.Equal("TLS 1.3", s.Protocol);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1800000000).LocalDateTime, s.ValidTo);
        Assert.False(s.CertificateError);
    }

    [Fact]
    public void PlainHttpHasNoCertificate()
    {
        var s = SecurityDetails.Parse("""{"visibleSecurityState":{"securityState":"insecure","securityStateIssueIds":["scheme-is-not-cryptographic"]}}""")!;
        Assert.Equal("insecure", s.State);
        Assert.Null(s.Subject);
    }

    [Fact]
    public void CertificateErrorsAreFlagged()
    {
        var s = SecurityDetails.Parse("""
            {"visibleSecurityState":{"securityState":"insecure-broken","certificateSecurityState":
             {"subjectName":"self-signed.test","issuer":"self-signed.test","validTo":1800000000,"certificateNetworkError":"net::ERR_CERT_AUTHORITY_INVALID"}}}
            """)!;
        Assert.True(s.CertificateError);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ not json")]
    [InlineData("""{"other":1}""")]
    public void JunkGivesNull(string json) => Assert.Null(SecurityDetails.Parse(json));

    [Fact]
    public void ShortUrlsAreLeftAlone() =>
        Assert.Equal("https://example.com/a", UrlText.ShortenMiddle("https://example.com/a", 60));

    [Fact]
    public void LongUrlsKeepTheirStartAndEnd()
    {
        var url = "https://example.com/" + new string('x', 200) + "/final-page.html";
        var s = UrlText.ShortenMiddle(url, 60);
        Assert.Equal(60, s.Length);
        Assert.StartsWith("https://example.com/", s);
        Assert.EndsWith("final-page.html", s);
        Assert.Contains('…', s);
    }
}
