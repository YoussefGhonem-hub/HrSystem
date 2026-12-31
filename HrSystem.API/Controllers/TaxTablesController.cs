using HrSystem.API.Authorization;
using HrSystem.API.Controllers.Shared;
using HrSystem.Application.Features.Payroll.TaxTables;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HrSystem.API.Controllers;

/// <summary>
/// MT-03 / PAY-01: income tax bands, personal exemption and social insurance limits per country and year.
/// Shared by every organization, so HR managers can read them and only a platform admin can change them.
/// </summary>
[Route("api/[controller]")]
[Authorize]
public class TaxTablesController : APIBaseController
{
    private readonly ISender _mediator;

    public TaxTablesController(ISender mediator)
    {
        _mediator = mediator;
    }

    [HttpGet]
    [Authorize(Policy = Policies.HrManagers)]
    public async Task<IActionResult> GetTaxTables([FromQuery] Guid? countryId = null, [FromQuery] int? year = null)
    {
        var result = await _mediator.Send(new GetTaxTablesQuery(countryId, year));
        return result.Match(response => Ok(response), errors => Problem(errors));
    }

    /// <summary>Replaces the whole tax table of a country and year (bands and personal exemption).</summary>
    [HttpPut("{countryId:guid}/{year:int}")]
    [Authorize(Policy = Policies.PlatformAdmin)]
    public async Task<IActionResult> UpsertTaxYear(Guid countryId, int year, [FromBody] UpsertTaxYearRequest body)
    {
        var result = await _mediator.Send(new UpsertTaxYearCommand(
            countryId, year, body.AnnualPersonalExemption, body.Bands ?? new(), body.IsActive, body.Description));
        return result.Match(response => Ok(response), errors => Problem(errors));
    }

    [HttpPut("{countryId:guid}/{year:int}/social-insurance")]
    [Authorize(Policy = Policies.PlatformAdmin)]
    public async Task<IActionResult> UpsertSocialInsurance(Guid countryId, int year, [FromBody] UpsertSocialInsuranceRequest body)
    {
        var result = await _mediator.Send(new UpsertSocialInsuranceRateCommand(
            countryId, year, body.EmployeeRate, body.EmployerRate,
            body.MinMonthlyInsurableWage, body.MaxMonthlyInsurableWage, body.IsActive, body.Description));
        return result.Match(response => Ok(response), errors => Problem(errors));
    }
}

public class UpsertTaxYearRequest
{
    public decimal AnnualPersonalExemption { get; set; }
    public List<TaxBandDto>? Bands { get; set; }
    public bool IsActive { get; set; } = true;
    public string? Description { get; set; }
}

public class UpsertSocialInsuranceRequest
{
    public decimal EmployeeRate { get; set; }
    public decimal EmployerRate { get; set; }
    public decimal MinMonthlyInsurableWage { get; set; }
    public decimal MaxMonthlyInsurableWage { get; set; }
    public bool IsActive { get; set; } = true;
    public string? Description { get; set; }
}
