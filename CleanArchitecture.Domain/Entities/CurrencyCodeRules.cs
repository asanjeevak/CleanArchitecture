using CleanArchitecture.Domain.Exceptions;

namespace CleanArchitecture.Domain.Entities;

internal static class CurrencyCodeRules
{
    public static string Validate(string? currencyCode)
    {
        if (currencyCode is null || currencyCode.Length != 3 || currencyCode.Any(character => character is < 'A' or > 'Z'))
        {
            throw new DomainValidationException("Currency code must be a three-letter uppercase code.");
        }

        return currencyCode;
    }
}