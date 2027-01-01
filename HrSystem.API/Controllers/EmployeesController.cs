using HrSystem.API.Authorization;
using HrSystem.API.Controllers.Shared;
using HrSystem.Shared.Constants;
using HrSystem.Application.Features.Employees.Commands.AssignDirectManager;
using HrSystem.Application.Features.Employees.Commands.AddEmployeeSalary;
using HrSystem.Application.Features.Employees.Commands.CreateEmployee;
using HrSystem.Application.Features.Employees.Commands.DeleteEmployee;
using HrSystem.Application.Features.Employees.Commands.SyncEmployeeAssets;
using HrSystem.Application.Features.Employees.Commands.SyncEmployeeDocuments;
using HrSystem.Application.Features.Employees.Commands.UpdateEmployee;
using HrSystem.Application.Features.Employees.Commands.UpdateEmployeeDocument;
using HrSystem.Application.Features.Employees.Commands.UpdateEmployeeAttendance;
using HrSystem.Application.Features.Employees.Commands.UpdateEmployeeJobInfo;
using HrSystem.Application.Features.Employees.Commands.UpdateEmployeePersonalInfo;
using HrSystem.Application.Features.Employees.Commands.UpdateEmployeePayroll;
using HrSystem.Application.Features.Employees.Commands.UploadEmployeeDocument;
using HrSystem.Application.Features.Employees.Commands.UploadMyDocument;
using HrSystem.Application.Features.Employees.Commands.ReviewEmployeeDocument;
using HrSystem.Application.Features.Employees.Queries.GetPendingEmployeeDocuments;
using HrSystem.Application.Features.Employees.Commands.UpdateMyContact;
using HrSystem.Application.Features.Employees.Commands.UpdateMyProfileImage;
using HrSystem.Application.Features.Employees.Commands.UpdateProfileImage;
using HrSystem.Application.Features.Employees.Commands.UpdateEmployeeRoles;
using HrSystem.Application.Features.Employees.Commands.UpdateEmployeeStatusAndProfile;
using HrSystem.Application.Features.Employees.Queries.GetEmployeeById;
using HrSystem.Application.Features.Employees.Queries.GetEmployeeDocuments;
using HrSystem.Application.Features.Employees.Queries.GetEmployeeSalaries;
using HrSystem.Application.Features.Employees.Queries.GetEmployeeDetails;
using HrSystem.Application.Features.Employees.Queries.GetMyDocuments;
using HrSystem.Application.Features.Employees.Queries.GetEmployeeDirectory;
using HrSystem.Application.Features.Employees.Queries.GetMyProfile;
using HrSystem.Application.Features.Employees.Queries.GetEmployeesList;
using HrSystem.Application.Features.LeaveBalances.Commands.UpsertEmployeeLeaveBalances;
using HrSystem.Domain.Enums;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using HrSystem.Application.Features.Users.Queries.GetAccountSettings;
using Microsoft.AspNetCore.Mvc;

namespace HrSystem.API.Controllers;

[Route("api/[controller]")]
[Authorize]
public class EmployeesController : APIBaseController
{
    private readonly ISender _mediator;
    public EmployeesController(ISender mediator)
    {
        _mediator = mediator;
    }
    /// <summary>
    /// Get a paginated list of employees with filters and sorting
    /// </summary>
    [HttpGet]
    [Authorize(Policy = Policies.HrStaffAndManagers)]
    public async Task<IActionResult> GetEmployees(
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 10,
        [FromQuery] string? searchTerm = null,
        [FromQuery] Guid? statusId = null,
        [FromQuery] Guid? departmentId = null,
        [FromQuery] Guid? branchId = null,
        [FromQuery] Guid? jobTitleId = null,
        [FromQuery] Guid? managerId = null,
        [FromQuery] string? sortBy = null,
        [FromQuery] bool sortDescending = false)
    {
        var query = new GetEmployeesListQuery(
            pageNumber,
            pageSize,
            searchTerm,
            statusId,
            departmentId,
            branchId,
            jobTitleId,
            managerId,
            sortBy,
            sortDescending);

        var result = await _mediator.Send(query);
        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }
    /// <summary>
    /// Account settings of the employee's user (employee details → Settings tab; EMP-09)
    /// </summary>
    [HttpGet("{id:guid}/account-settings")]
    [Authorize(Policy = Policies.HrManagers)]
    public async Task<IActionResult> GetEmployeeAccountSettings(Guid id)
    {
        var result = await _mediator.Send(new GetAccountSettingsQuery(id, AccountSettingsTarget.Employee));
        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = Policies.HrStaffAndManagers)]
    public async Task<IActionResult> GetEmployeeById(Guid id)
    {
        var query = new GetEmployeeByIdQuery(id);
        var result = await _mediator.Send(query);

        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Update payroll configuration for a specific employee (salary, allowances, deductions, payment method)
    /// </summary>
    [HttpPut("{employeeId:guid}/payroll")]
    [Authorize(Policy = Policies.HrManagers)]
    public async Task<IActionResult> UpdateEmployeePayroll(Guid employeeId, [FromBody] UpdateEmployeePayrollCommand command)
    {
        if (employeeId != command.EmployeeId)
        {
            return BadRequest("ID mismatch");
        }

        var result = await _mediator.Send(command);

        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Create a new employee with full details
    /// </summary>
    [HttpPost("full")]
    [Authorize(Policy = Policies.HrStaff)]
    public async Task<IActionResult> CreateEmployee([FromForm] CreateEmployeeFullCommand command)
    {
        // Manually bind nested IFormFile lists – ASP.NET model binder doesn't auto-bind
        // IFormFile inside deeply nested array objects from multipart form data
        if (command.Documents?.Types != null)
        {
            for (var i = 0; i < command.Documents.Types.Count; i++)
            {
                var prefix = $"documents.types[{i}].attachments";
                var files = Request.Form.Files
                    .Where(f => f.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (files.Count > 0)
                {
                    command.Documents.Types[i].Attachments = files;
                }
            }
        }

        // Manually bind nested IFormFile for asset image payloads
        // e.g. assets.assets[0].image in multipart form-data
        if (command.Assets?.Assets != null)
        {
            for (var i = 0; i < command.Assets.Assets.Count; i++)
            {
                var imagePrefix = $"assets.assets[{i}].image";
                var imageFile = Request.Form.Files.FirstOrDefault(f =>
                    f.Name.Equals(imagePrefix, StringComparison.OrdinalIgnoreCase) ||
                    f.Name.StartsWith(imagePrefix + "[", StringComparison.OrdinalIgnoreCase));

                if (imageFile != null)
                {
                    command.Assets.Assets[i].Image = imageFile;
                }
            }
        }

        var result = await _mediator.Send(command);

        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Get full employee details (personal info, job info, latest payroll summary, recent attendance, documents, assets)
    /// </summary>
    [HttpGet("{id:guid}/details")]
    [Authorize(Policy = Policies.AnyUser)]
    public async Task<IActionResult> GetEmployeeDetails(Guid id, [FromQuery] int attendanceRecentCount = 30)
    {
        var result = await _mediator.Send(new GetEmployeeDetailsQuery(id, attendanceRecentCount));

        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Get personal information for the currently logged-in user
    /// </summary>
    [HttpGet("me")]
    [Authorize(Policy = Policies.AnyUser)]
    public async Task<IActionResult> GetMyProfile()
    {
        var result = await _mediator.Send(new GetMyProfileQuery());

        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// D-21: the company directory. Name, job title and department of every current employee for everyone in the
    /// organization; the phone only for the direct manager, HR in scope and the employee.
    /// </summary>
    [HttpGet("directory")]
    [Authorize(Policy = Policies.TenantMembers)]
    public async Task<IActionResult> GetDirectory(
        [FromQuery] string? search,
        [FromQuery] Guid? departmentId,
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 20)
    {
        var result = await _mediator.Send(new GetEmployeeDirectoryQuery(search, departmentId, pageNumber, pageSize));

        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Get documents for the currently logged-in user grouped by category
    /// </summary>
    [HttpGet("me/documents")]
    [Authorize(Policy = Policies.AnyUser)]
    public async Task<IActionResult> GetMyDocuments()
    {
        var result = await _mediator.Send(new GetMyDocumentsQuery());

        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// D-07 / MOB-GAP-09: the employee updates their own phone, address and emergency contact (no approval).
    /// </summary>
    [HttpPut("me/contact")]
    [Authorize(Policy = Policies.AnyUser)]
    public async Task<IActionResult> UpdateMyContact([FromBody] UpdateMyContactCommand command)
    {
        var result = await _mediator.Send(command);
        return result.Match(response => Ok(response), errors => Problem(errors));
    }

    /// <summary>
    /// Update the current user's profile image (stored on S3)
    /// </summary>
    [HttpPost("me/profile-image")]
    [Authorize(Policy = Policies.AnyUser)]
    public async Task<IActionResult> UpdateMyProfileImage([FromForm] UpdateMyProfileImageCommand command)
    {
        var result = await _mediator.Send(command);

        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// D-20 (GAP-23): the employee uploads their own national ID, certificate or medical report. It waits for HR
    /// approval before it is part of the record; the employment contract stays HR's.
    /// </summary>
    [HttpPost("me/documents")]
    [Authorize(Policy = Policies.TenantMembers)]
    public async Task<IActionResult> UploadMyDocument([FromForm] UploadMyDocumentCommand command) =>
        (await _mediator.Send(command)).Match(response => Ok(response), errors => Problem(errors));

    /// <summary>D-20: HR's queue of documents employees uploaded (own branch; the organization admin sees all).</summary>
    [HttpGet("documents/pending")]
    [Authorize(Policy = Policies.HrStaff)]
    public async Task<IActionResult> GetPendingDocuments() =>
        (await _mediator.Send(new GetPendingEmployeeDocumentsQuery())).Match(response => Ok(response), errors => Problem(errors));

    /// <summary>D-20: HR approves or rejects a document an employee uploaded (a rejection needs a note).</summary>
    [HttpPost("documents/{documentId:guid}/review")]
    [Authorize(Policy = Policies.HrStaff)]
    public async Task<IActionResult> ReviewDocument(Guid documentId, [FromBody] ReviewDocumentRequest request) =>
        (await _mediator.Send(new ReviewEmployeeDocumentCommand(documentId, request.Approve, request.Note)))
            .Match(response => Ok(response), errors => Problem(errors));

    /// <summary>
    /// Get documents for a specific employee (HR or owner)
    /// </summary>
    [HttpGet("{id:guid}/documents")]
    [Authorize(Policy = Policies.HrStaff)]
    public async Task<IActionResult> GetEmployeeDocuments(Guid id)
    {
        var result = await _mediator.Send(new GetEmployeeDocumentsQuery(id));

        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Get a pre-signed download URL for an employee document
    /// </summary>
    [HttpGet("documents/{documentId:guid}/download-url")]
    [Authorize(Policy = Policies.HrStaff)]
    public async Task<IActionResult> GetDocumentDownloadUrl(Guid documentId)
    {
        var result = await _mediator.Send(new GetEmployeeDocumentDownloadUrlQuery(documentId));

        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Download an employee document file directly
    /// </summary>
    [HttpGet("documents/{documentId:guid}/download")]
    [Authorize(Policy = Policies.HrStaff)]
    public async Task<IActionResult> DownloadDocument(Guid documentId)
    {
        var result = await _mediator.Send(new DownloadEmployeeDocumentQuery(documentId));

        return result.Match(
            file => File(file.Contents, file.ContentType, file.FileName),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Upload a document for a specific employee (HR or owner)
    /// </summary>
    [HttpPost("{id:guid}/documents")]
    [Authorize(Policy = Policies.HrStaff)]
    public async Task<IActionResult> UploadEmployeeDocument(Guid id, [FromForm] UploadEmployeeDocumentCommand command)
    {
        if (id != command.EmployeeId)
        {
            return BadRequest("ID mismatch");
        }

        var result = await _mediator.Send(command);

        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Update profile image for a specific employee (HR/admin)
    /// </summary>
    [HttpPost("{id:guid}/profile-image")]
    [Authorize(Policy = Policies.HrStaff)]
    public async Task<IActionResult> UpdateEmployeeProfileImage(Guid id, [FromForm] UpdateProfileImageCommand command)
    {
        if (id != command.EmployeeId)
        {
            // Ensure route id is authoritative
            command = command with { EmployeeId = id };
        }

        var result = await _mediator.Send(command);

        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Update roles for a specific employee (HR/admin)
    /// </summary>
    [HttpPut("{id:guid}/roles")]
    [Authorize(Policy = Policies.HrManagers)]
    public async Task<IActionResult> UpdateEmployeeRoles(Guid id, [FromBody] UpdateEmployeeRolesCommand command)
    {
        if (id != command.EmployeeId)
        {
            command = command with { EmployeeId = id };
        }

        var result = await _mediator.Send(command);

        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Update an existing employee document with optional file replacement (HR or owner)
    /// </summary>
    [HttpPut("documents/{documentId:guid}")]
    [Authorize(Policy = Policies.HrStaff)]
    public async Task<IActionResult> UpdateEmployeeDocument(Guid documentId, [FromForm] UpdateEmployeeDocumentCommand command)
    {
        if (documentId != command.DocumentId)
        {
            return BadRequest("Document ID mismatch");
        }

        var result = await _mediator.Send(command);

        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Sync employee documents: create new, update existing, delete removed
    /// - Documents with DocumentId: update existing
    /// - Documents without DocumentId: create new
    /// - Documents in DB but not in request: delete
    /// </summary>
    [HttpPut("{id:guid}/documents/sync")]
    [Authorize(Policy = Policies.HrStaff)]
    public async Task<IActionResult> SyncEmployeeDocuments(Guid id, [FromForm] SyncEmployeeDocumentsCommand command)
    {
        if (id != command.EmployeeId)
        {
            return BadRequest("Employee ID mismatch");
        }

        var result = await _mediator.Send(command);

        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Get salaries for a specific employee (HR or owner)
    /// </summary>
    [HttpGet("{id:guid}/salaries")]
    [Authorize(Policy = Policies.HrManagers)]
    public async Task<IActionResult> GetEmployeeSalaries(Guid id)
    {
        var result = await _mediator.Send(new GetEmployeeSalariesQuery(id));

        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Add salary for a specific employee (HR or owner)
    /// </summary>
    [HttpPost("{id:guid}/salaries")]
    [Authorize(Policy = Policies.HrManagers)]
    public async Task<IActionResult> AddEmployeeSalary(Guid id, [FromBody] AddEmployeeSalaryCommand command)
    {
        if (id != command.EmployeeId)
        {
            return BadRequest("ID mismatch");
        }

        var result = await _mediator.Send(command);

        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Update personal information for an existing employee
    /// </summary>
    [HttpPut("{employeeId:guid}/personal-info")]
    [Authorize(Policy = Policies.HrStaff)]
    public async Task<IActionResult> UpdateEmployeePersonalInfo(Guid employeeId, [FromBody] UpdateEmployeePersonalInfoCommand command)
    {
        if (employeeId != command.EmployeeId)
        {
            return BadRequest("ID mismatch");
        }

        var result = await _mediator.Send(command);

        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Update attendance configuration for an existing employee.
    /// </summary>
    [HttpPut("{id:guid}/attendance")]
    [Authorize(Policy = Policies.HrStaff)]
    public async Task<IActionResult> UpdateEmployeeAttendance(Guid id, [FromBody] UpdateEmployeeAttendanceCommand command)
    {
        if (id != command.EmployeeId)
        {
            return BadRequest("ID mismatch");
        }

        var result = await _mediator.Send(command);

        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Update job information for an existing employee
    /// </summary>
    [HttpPut("{employeeId:guid}/job-info")]
    [Authorize(Policy = Policies.HrStaff)]
    public async Task<IActionResult> UpdateEmployeeJobInfo(Guid employeeId, [FromBody] UpdateEmployeeJobInfoCommand command)
    {
        if (employeeId != command.EmployeeId)
        {
            return BadRequest("ID mismatch");
        }

        var result = await _mediator.Send(command);

        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Update employee status and/or profile picture
    /// </summary>
    [HttpPost("{employeeId:guid}/status-profile")]
    [Authorize(Policy = Policies.HrManagers)]
    public async Task<IActionResult> UpdateEmployeeStatusAndProfile(Guid employeeId, [FromForm] UpdateEmployeeStatusAndProfileCommand command)
    {
        if (employeeId != command.EmployeeId)
        {
            return BadRequest("ID mismatch");
        }

        var result = await _mediator.Send(command);

        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Assign direct manager to an existing employee (command as parameter)
    /// </summary>
    [HttpPost("direct-manager")]
    [Authorize(Policy = Policies.HrStaff)]
    public async Task<IActionResult> AssignDirectManager([FromBody] AssignDirectManagerCommand command)
    {
        var result = await _mediator.Send(command);
        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Update an existing employee
    /// </summary>
    [HttpPut("{id:guid}")]
    [Authorize(Policy = Policies.HrStaff)]
    public async Task<IActionResult> UpdateEmployee(Guid id, [FromBody] UpdateEmployeeCommand command)
    {
        if (id != command.Id)
        {
            return BadRequest("ID mismatch");
        }

        var result = await _mediator.Send(command);

        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Delete an employee (soft delete)
    /// </summary>
    [HttpDelete("{id:guid}")]
    [Authorize(Policy = Policies.HrManagers)]
    public async Task<IActionResult> DeleteEmployee(Guid id)
    {
        var command = new DeleteEmployeeCommand(id);
        var result = await _mediator.Send(command);

        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Sync employee assets (create new, update existing, remove by ID)
    /// - Assets with AssetId: update existing
    /// - Assets without AssetId: create new
    /// - AssetsToRemove: list of asset IDs to delete
    /// </summary>
    [HttpPut("{id:guid}/assets/sync")]
    [Authorize(Policy = Policies.HrStaff)]
    public async Task<IActionResult> SyncEmployeeAssets(Guid id, [FromBody] SyncEmployeeAssetsCommand command)
    {
        if (id != command.EmployeeId)
        {
            return BadRequest("Employee ID mismatch");
        }

        var result = await _mediator.Send(command);

        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Update leave balances for an employee.
    /// Maps the frontend payload (leavePolicyId/totalDays) to the backend UpsertEmployeeLeaveBalancesCommand.
    /// </summary>
    [HttpPut("{employeeId:guid}/leave-balances")]
    [Authorize(Policy = Policies.HrStaff)]
    public async Task<IActionResult> UpdateLeaveBalances(Guid employeeId, [FromBody] UpdateLeaveBalancesRequest request)
    {
        if (request?.LeaveBalances == null || request.LeaveBalances.Count == 0)
        {
            return BadRequest("At least one leave balance allocation is required.");
        }

        var allocations = request.LeaveBalances
            .Select(lb => new LeaveBalanceAllocationPayload(
                VacationTypeId: Guid.Parse(lb.LeavePolicyId),
                AllocatedDays: lb.TotalDays,
                CarryOverDays: lb.CarriedForwardDays,
                ManualAdjustmentDays: null,
                Notes: null
            ))
            .ToArray();

        var command = new UpsertEmployeeLeaveBalancesCommand(
            employeeId,
            request.Year,
            allocations
        );

        var result = await _mediator.Send(command);
        return result.Match(Ok, Problem);
    }

    public class UpdateLeaveBalancesRequest
    {
        public int Year { get; set; }
        public List<UpdateLeaveBalanceItem> LeaveBalances { get; set; } = new();
    }

    public class UpdateLeaveBalanceItem
    {
        public string LeavePolicyId { get; set; } = "";
        public decimal TotalDays { get; set; }
        public decimal? CarriedForwardDays { get; set; }
    }
}

/// <summary>D-20: HR's decision on a document an employee uploaded.</summary>
public record ReviewDocumentRequest(bool Approve, string? Note);
