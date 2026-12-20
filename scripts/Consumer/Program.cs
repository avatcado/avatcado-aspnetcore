using Avatcado;
using Avatcado.AspNetCore;
using Avatcado.Testing;
using Avatcado.Contract;
using Microsoft.Extensions.DependencyInjection;

var fixtures = ContractSuite.Read("contract-v1.json");
if (args is ["--gateway"])
{
    try
    {
        var origin = ContractSuite.Loopback(Environment.GetEnvironmentVariable("AVATCADO_BASE_URL"));
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var services = new ServiceCollection();
        services.AddAvatcado(o =>
        {
            o.ApiKey = ContractSuite.Key;
            o.BaseUrl = origin.AbsoluteUri;
            o.Timeout = TimeSpan.FromMinutes(5);
            o.MaxRetries = 0;
        });
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var client = scope.ServiceProvider.GetRequiredService<AvatcadoClient>();
        await ContractSuite.GatewayAsync(fixtures, client, origin, stop.Token);
        Console.WriteLine("Verified 53 gateway operations and five signed callbacks.");
        return 0;
    }
    catch (Exception)
    {
        Console.Error.WriteLine("Gateway checks failed. Check the loopback broker and revision.");
        return 1;
    }
}

if (args.Length != 0) return 2;
using var fake = new FakeHandler().Vat("DE111111111").Fail();
var offline = new ServiceCollection().AddAvatcadoForTesting(fake);
using (var provider = offline.BuildServiceProvider(validateScopes: true))
using (var scope = provider.CreateScope())
{
    var validator = scope.ServiceProvider.GetRequiredService<IRegistrationValidator>();
    if (!new VatNumberAttribute().IsValid("DE111111111") || new EoriNumberAttribute().IsValid("GB123") ||
        (await validator.CheckVatAsync("DE111111111")).Status != RegistrationStatus.Registered ||
        (await validator.CheckEoriAsync("GB111111111111")).Status != RegistrationStatus.Unavailable)
        throw new InvalidOperationException("Dependency injection or validation failed.");
    fake.AssertDone();
}

foreach (var entry in fixtures.GetProperty("cases").EnumerateArray())
    await ContractSuite.OfflineAsync(entry, CancellationToken.None);
await ContractSuite.CheckCallbacksAsync(fixtures, CancellationToken.None);
Console.WriteLine("Verified 53 offline operations and five signed callbacks.");
return 0;
