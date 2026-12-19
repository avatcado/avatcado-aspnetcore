using System.ComponentModel.DataAnnotations;

namespace Avatcado.AspNetCore.Tests;

public sealed class LocalTests
{
    [Theory]
    [InlineData("DE111111111", true)]
    [InlineData("CHE-123.456.788 MWST", true)]
    [InlineData("ABN 51 824 753 556", true)]
    [InlineData("DE123", false)]
    [InlineData("ZZ123", false)]
    [InlineData("", true)]
    [InlineData(null, true)]
    public void VatAttributeIsLocalAndOptional(string? value, bool expected) =>
        Assert.Equal(expected, new VatNumberAttribute().IsValid(value));

    [Theory]
    [InlineData("EL123", true)]
    [InlineData("GB111111111111", true)]
    [InlineData("GB123", false)]
    [InlineData("NO123", false)]
    [InlineData("", true)]
    [InlineData(null, true)]
    public void EoriAttributeIsSeparateAndOptional(string? value, bool expected) =>
        Assert.Equal(expected, new EoriNumberAttribute().IsValid(value));

    [Fact]
    public void ModelValidationSupportsRequiredAndCustomMessages()
    {
        var customer = new Customer { Vat = "DE123" };
        var results = new List<ValidationResult>();
        Assert.False(Validator.TryValidateObject(customer, new(customer), results, validateAllProperties: true));
        Assert.Equal("Check the VAT number.", Assert.Single(results).ErrorMessage);
        customer.Vat = null;
        results.Clear();
        Assert.False(Validator.TryValidateObject(customer, new(customer), results, validateAllProperties: true));
        Assert.Contains("required", Assert.Single(results).ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class Customer
    {
        [Required, VatNumber(ErrorMessage = "Check the VAT number.")]
        public string? Vat { get; set; }
    }
}
