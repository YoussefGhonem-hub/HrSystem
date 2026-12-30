namespace HrSystem.Application.Common.Billing;

/// <summary>
/// D-04 / ORG-10: a plan price is a price per employee. The subscription screen and the monthly invoice
/// compute the total with this one function, so what the super admin sees is what the invoice charges.
/// </summary>
public static class SubscriptionPricing
{
    public static decimal Total(decimal pricePerEmployee, int billableEmployees) =>
        decimal.Round(pricePerEmployee * billableEmployees, 2, MidpointRounding.AwayFromZero);
}
