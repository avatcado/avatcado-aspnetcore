using System.ComponentModel.DataAnnotations;

namespace Avatcado.AspNetCore;

/// <summary>Check optional VAT and GST syntax locally. Add <see cref="RequiredAttribute"/> to require input.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter)]
public sealed class VatNumberAttribute : ValidationAttribute
{
    /// <summary>Create a local validation rule. Customize ErrorMessage for your form.</summary>
    public VatNumberAttribute() : base("Enter a supported VAT or GST number for {0}, including its prefix.") { }

    /// <inheritdoc />
    public override bool IsValid(object? value) => value is null or "" ||
        value is string text && NumberFormats.CheckVat(text) == FormatStatus.Recognized;
}

/// <summary>Check optional EORI syntax locally. Add <see cref="RequiredAttribute"/> to require input.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter)]
public sealed class EoriNumberAttribute : ValidationAttribute
{
    /// <summary>Create a local validation rule. Customize ErrorMessage for your form.</summary>
    public EoriNumberAttribute() : base("Enter a supported EORI number for {0}, including its prefix.") { }

    /// <inheritdoc />
    public override bool IsValid(object? value) => value is null or "" ||
        value is string text && NumberFormats.CheckEori(text) == FormatStatus.Recognized;
}
