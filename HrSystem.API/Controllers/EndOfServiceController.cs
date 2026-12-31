using HrSystem.Application.Features.Organizations.Common;
using HrSystem.API.Authorization;
using HrSystem.API.Controllers.Shared;
using HrSystem.Application.Features.Payroll.EndOfService;
using HrSystem.Domain.Entities.Payroll;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HrSystem.API.Controllers;

/// <summary>D-06: the organization's end-of-service policies. HR reads, the organization admin changes.</summary>
[Route("api/end-of-service")]
[Authorize]
[RequiresModule(PlanModule.Payroll)] // ORG-06
public class EndOfServiceController : APIBaseController
{
    private readonly ISender _mediator;

    public EndOfServiceController(ISender mediator) => _mediator = mediator;

    /// <summary>The ready-made policies (Saudi Arabia, UAE, Egypt locked until a legal review, company policy).</summary>
    [HttpGet("templates")]
    [Authorize(Policy = Policies.TenantHr)]
    public async Task<IActionResult> GetTemplates() =>
        (await _mediator.Send(new GetEndOfServiceTemplatesQuery())).Match(Ok, Problem);

    [HttpGet("policies")]
    [Authorize(Policy = Policies.TenantHr)]
    public async Task<IActionResult> GetPolicies() =>
        (await _mediator.Send(new GetEndOfServicePoliciesQuery())).Match(Ok, Problem);

    [HttpPost("policies")]
    [Authorize(Policy = Policies.OrganizationAdmin)]
    public async Task<IActionResult> CreatePolicy([FromBody] CreateEndOfServicePolicyRequest body) =>
        (await _mediator.Send(new CreateEndOfServicePolicyCommand(body.Template, body.Name, body.IsOrganizationDefault))).Match(Ok, Problem);

    [HttpPut("policies/{id:guid}")]
    [Authorize(Policy = Policies.OrganizationAdmin)]
    public async Task<IActionResult> UpdatePolicy(Guid id, [FromBody] EndOfServicePolicyDto body) =>
        (await _mediator.Send(new UpdateEndOfServicePolicyCommand(id, body))).Match(Ok, Problem);

    [HttpDelete("policies/{id:guid}")]
    [Authorize(Policy = Policies.OrganizationAdmin)]
    public async Task<IActionResult> DeletePolicy(Guid id) =>
        (await _mediator.Send(new DeleteEndOfServicePolicyCommand(id))).Match(Ok, Problem);

    /// <summary>A branch's own policy (null: the organization default).</summary>
    [HttpPut("branches/{branchId:guid}/policy")]
    [Authorize(Policy = Policies.OrganizationAdmin)]
    public async Task<IActionResult> SetBranchPolicy(Guid branchId, [FromBody] SetBranchEndOfServicePolicyRequest body) =>
        (await _mediator.Send(new SetBranchEndOfServicePolicyCommand(branchId, body.PolicyId))).Match(Ok, Problem);
}

/// <summary>EMP-17: the final settlement of a leaving employee: preview, draft, approve, pay.
/// HR managers and the organization admin only: the settlement shows the salary, which HR staff do not see (D-08).</summary>
[Route("api/final-settlements")]
[Authorize]
[RequiresModule(PlanModule.Payroll)] // ORG-06
public class FinalSettlementsController : APIBaseController
{
    private readonly ISender _mediator;

    public FinalSettlementsController(ISender mediator) => _mediator = mediator;

    /// <summary>The full calculation, not saved.</summary>
    [HttpPost("preview")]
    [Authorize(Policy = Policies.TenantHrManagers)]
    public async Task<IActionResult> Preview([FromBody] FinalSettlementRequest body) =>
        (await _mediator.Send(new PreviewFinalSettlementCommand(body.EmployeeId, body.LastWorkingDate, body.Reason, body.AssetDeductions, body.Notes))).Match(Ok, Problem);

    [HttpPost]
    [Authorize(Policy = Policies.TenantHrManagers)]
    public async Task<IActionResult> Create([FromBody] FinalSettlementRequest body) =>
        (await _mediator.Send(new CreateFinalSettlementCommand(body.EmployeeId, body.LastWorkingDate, body.Reason, body.AssetDeductions, body.Notes))).Match(Ok, Problem);

    [HttpGet]
    [Authorize(Policy = Policies.TenantHrManagers)]
    public async Task<IActionResult> List([FromQuery] Guid? employeeId = null, [FromQuery] FinalSettlementStatus? status = null) =>
        (await _mediator.Send(new GetFinalSettlementsQuery(employeeId, status))).Match(Ok, Problem);

    /// <summary>The caller's own settlement, once paid.</summary>
    [HttpGet("my")]
    [Authorize(Policy = Policies.TenantMembers)]
    public async Task<IActionResult> Mine() =>
        (await _mediator.Send(new GetMyFinalSettlementsQuery())).Match(Ok, Problem);

    /// <summary>HR of the branch at any status; the employee their own once paid (checked in the handler).</summary>
    [HttpGet("{id:guid}")]
    [Authorize(Policy = Policies.TenantMembers)]
    public async Task<IActionResult> Get(Guid id) =>
        (await _mediator.Send(new GetFinalSettlementQuery(id))).Match(Ok, Problem);

    [HttpGet("{id:guid}/pdf")]
    [Authorize(Policy = Policies.TenantMembers)]
    public async Task<IActionResult> Pdf(Guid id) =>
        (await _mediator.Send(new GetFinalSettlementPdfQuery(id))).Match(
            bytes => File(bytes, "application/pdf", $"final-settlement-{id:N}.pdf"), Problem);

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = Policies.TenantHrManagers)]
    public async Task<IActionResult> Delete(Guid id) =>
        (await _mediator.Send(new DeleteFinalSettlementCommand(id))).Match(Ok, Problem);

    [HttpPost("{id:guid}/approve")]
    [Authorize(Policy = Policies.TenantHrManagers)]
    public async Task<IActionResult> Approve(Guid id) =>
        (await _mediator.Send(new ApproveFinalSettlementCommand(id))).Match(Ok, Problem);

    /// <summary>OA only: a different amount with a written reason (audited). A null amount removes it.</summary>
    [HttpPost("{id:guid}/override")]
    [Authorize(Policy = Policies.OrganizationAdmin)]
    public async Task<IActionResult> Override(Guid id, [FromBody] OverrideFinalSettlementRequest body) =>
        (await _mediator.Send(new OverrideFinalSettlementCommand(id, body.Amount, body.Reason))).Match(Ok, Problem);

    [HttpPost("{id:guid}/mark-paid")]
    [Authorize(Policy = Policies.TenantHrManagers)]
    public async Task<IActionResult> MarkPaid(Guid id) =>
        (await _mediator.Send(new MarkFinalSettlementPaidCommand(id))).Match(Ok, Problem);
}

public class CreateEndOfServicePolicyRequest
{
    public EndOfServiceTemplate Template { get; set; }
    public string? Name { get; set; }
    public bool IsOrganizationDefault { get; set; }
}

public class SetBranchEndOfServicePolicyRequest
{
    public Guid? PolicyId { get; set; }
}

public class FinalSettlementRequest
{
    public Guid EmployeeId { get; set; }
    public DateTime LastWorkingDate { get; set; }
    public SeparationReason Reason { get; set; }
    public List<AssetDeductionInput>? AssetDeductions { get; set; }
    public string? Notes { get; set; }
}

public class OverrideFinalSettlementRequest
{
    public decimal? Amount { get; set; }
    public string? Reason { get; set; }
}
