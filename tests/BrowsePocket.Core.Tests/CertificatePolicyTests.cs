using BrowsePocket.Browser;
using Xunit;

namespace BrowsePocket.Core.Tests;

public class CertificatePolicyTests
{
    [Fact]
    public void The_page_being_loaded_gets_the_error_page()
    {
        Assert.True(CertificatePolicy.IsThePageItself("https://self-signed.example/", "https://self-signed.example/", null));
        Assert.True(CertificatePolicy.IsThePageItself("https://self-signed.example/a?b=1", null, "https://self-signed.example/a?b=1"));
    }

    [Fact]
    public void A_fragment_and_letter_case_in_the_address_do_not_matter()
    {
        Assert.True(CertificatePolicy.IsThePageItself("https://Example.com/Page", "https://example.com/Page#section"));
        Assert.True(CertificatePolicy.IsThePageItself("https://example.com/Page#top", "https://example.com/Page"));
    }

    [Fact]
    public void A_background_request_to_another_server_fails_quietly()
    {
        // Netflix's private partner endpoint, called from www.netflix.com/browse.
        Assert.False(CertificatePolicy.IsThePageItself("https://privatecrosspartner.tls.prod.netflix.net/", "https://www.netflix.com/browse", "https://www.netflix.com/browse"));
    }

    [Fact]
    public void A_background_request_to_the_same_server_but_another_path_fails_quietly()
    {
        Assert.False(CertificatePolicy.IsThePageItself("https://example.com/api/data", "https://example.com/", "https://example.com/"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Nothing_to_compare_is_not_the_page(string? request)
    {
        Assert.False(CertificatePolicy.IsThePageItself(request, "https://example.com/"));
        Assert.False(CertificatePolicy.IsThePageItself("https://example.com/"));
        Assert.False(CertificatePolicy.IsThePageItself("https://example.com/", null, ""));
    }
}
