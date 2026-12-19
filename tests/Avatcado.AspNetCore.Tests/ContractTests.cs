using System.Text.Json;
using Avatcado.Contract;

namespace Avatcado.AspNetCore.Tests;

public sealed class ContractTests
{
    private static readonly JsonElement Fixtures =
        ContractSuite.Read(Path.Combine(AppContext.BaseDirectory, "contract-v1.json"));

    public static IEnumerable<object[]> Cases => Fixtures.GetProperty("cases").EnumerateArray()
        .Select(sample => new object[] { sample.GetProperty("id").GetString()! });

    [Theory]
    [MemberData(nameof(Cases))]
    public Task ExpectedRequestAndTypedResponse(string id) =>
        ContractSuite.OfflineAsync(Fixtures.GetProperty("cases").EnumerateArray()
            .Single(sample => sample.GetProperty("id").GetString() == id), TestContext.Current.CancellationToken);

    [Fact]
    public Task AllCallbacksAndMutations() => ContractSuite.CheckCallbacksAsync(Fixtures, TestContext.Current.CancellationToken);

    [Theory]
    [InlineData("")]
    [InlineData("https://api.avatcado.com")]
    [InlineData("http://localhost:5000")]
    [InlineData("http://127.0.0.1:65636")]
    [InlineData("http://127.0.0.1:8500/path")]
    [InlineData("http://127.0.0.1:8000@server.example")]
    public void OnlyAnExplicitNumericBrokerIsAllowed(string url) =>
        Assert.Throws<InvalidOperationException>(() => ContractSuite.Loopback(url));
}
