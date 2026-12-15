using MedicalTrading.ApiClient;

namespace MedicalTrading.Tests.Client;

public sealed class ApiEndpointTests
{
    [Theory]
    [InlineData("192.168.1.10:5080", "http://192.168.1.10:5080/")]
    [InlineData("https://MAIN-PC:5443", "https://main-pc:5443/")]
    [InlineData("http://localhost:5080/", "http://localhost:5080/")]
    public void Accepts_addresses_users_typically_type(string input, string expected)
    {
        Assert.True(ApiEndpoint.TryParse(input, out var uri));
        Assert.Equal(expected, uri!.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("ftp://server")]
    [InlineData("http://")]
    public void Rejects_invalid_addresses(string input) => Assert.False(ApiEndpoint.TryParse(input, out _));

    [Fact]
    public void Resolves_routes_relative_to_base() =>
        Assert.Equal("http://srv:5080/api/v1/auth/login", new ApiEndpoint("srv:5080").Resolve("api/v1/auth/login").ToString());
}
