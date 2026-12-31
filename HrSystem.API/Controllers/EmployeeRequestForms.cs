using Microsoft.AspNetCore.Http;
using System;

namespace HrSystem.API.Controllers;

// Request bodies of the EmployeeRequests endpoints.

public record CancelRequestDto
{
    public string? Reason { get; init; }
}

public record ApprovalDto
{
    public bool IsApproved { get; init; }
    public string? Comments { get; init; }
    // Loan-specific fields (used when HR approves a Personal/Loan request)
    public decimal? LoanAmount { get; init; }
    public int? LoanInstallmentMonths { get; init; }
    public decimal? LoanMonthlyDeduction { get; init; }
    public DateTime? LoanStartDate { get; init; }
    /// <summary>Training: the budget HR approves (defaults to the estimated cost).</summary>
    public decimal? TrainingApprovedBudget { get; init; }
    /// <summary>Feedback: HR's reply, shown to the employee.</summary>
    public string? FeedbackResponse { get; init; }
}

public record CompleteTrainingDto(bool CertificationObtained, string? CertificateUrl);

public record SubmitVacationRequestDto
{
    public string Title { get; init; } = string.Empty;
    public string? Description { get; init; }
    public DateTime StartDate { get; init; }
    public DateTime EndDate { get; init; }
    public Guid VacationTypeId { get; init; }
    /// <summary>Ignored (REQ-05: the server counts the days); still accepted from installed apps.</summary>
    public decimal TotalDays { get; init; }
    /// <summary>REQ-05: half a day on a single working day.</summary>
    public bool IsHalfDay { get; init; }
    public IFormFile? Attachment { get; init; }
    public string? EmergencyContactName { get; init; }
    public string? EmergencyContactPhone { get; init; }
    public Guid? EmployeeId { get; init; }
    public Guid? BranchId { get; init; }
}

public record SubmitTrainingRequestDto
{
    public string Title { get; init; } = string.Empty;
    public string? Description { get; init; }
    public Guid TrainingTypeId { get; init; }
    public string TrainingName { get; init; } = string.Empty;
    public string? TrainingProvider { get; init; }
    public string? TrainingLocation { get; init; }
    public DateTime TrainingStartDate { get; init; }
    public DateTime TrainingEndDate { get; init; }
    public int DurationDays { get; init; }
    public decimal? EstimatedCost { get; init; }
    public string? Currency { get; init; }
    public string? Objectives { get; init; }
    public string? ExpectedOutcome { get; init; }
    public IFormFile? Attachment { get; init; }
    public Guid? EmployeeId { get; init; }
    public Guid? BranchId { get; init; }
}

public record SubmitPermissionRequestDto
{
    public string Title { get; init; } = string.Empty;
    public string? Description { get; init; }
    public DateTime PermissionDate { get; init; }
    public TimeSpan? FromTime { get; init; }
    public TimeSpan? ToTime { get; init; }
    public decimal TotalHours { get; init; }
    public Guid PermissionTypeId { get; init; }
    public string Reason { get; init; } = string.Empty;
    public IFormFile? Attachment { get; init; }
    public Guid? EmployeeId { get; init; }
    public Guid? BranchId { get; init; }
}

public record SubmitAttendanceCorrectionRequestDto
{
    public string? Title { get; init; }
    public string? Description { get; init; }
    public Guid AttendanceCorrectionTypeId { get; init; }
    public DateTime AttendanceDate { get; init; }
    public TimeSpan? CorrectedTime { get; init; }
    public string? Reason { get; init; }
    public IFormFile? Attachment { get; init; }
    public Guid? EmployeeId { get; init; }
    public Guid? BranchId { get; init; }
}

public record SubmitMiscellaneousRequestDto
{
    public string Title { get; init; } = string.Empty;
    public string? Description { get; init; }
    public DateTime? StartDate { get; init; }
    public DateTime? EndDate { get; init; }
    public Guid MiscellaneousTypeId { get; init; }
    public string? AdditionalNotes { get; init; }
    public string? ReferenceNumber { get; init; }
    public string? Priority { get; init; }
    public DateTime? ExpectedCompletionDate { get; init; }
    public IFormFile? Attachment { get; init; }
    public Guid? EmployeeId { get; init; }
    public Guid? BranchId { get; init; }
}

public record SubmitPersonalRequestDto
{
    public string Title { get; init; } = string.Empty;
    public string? Description { get; init; }
    public DateTime? StartDate { get; init; }
    public DateTime? EndDate { get; init; }
    public Guid PersonalTypeId { get; init; }
    public string? Reason { get; init; }
    public bool IsUrgent { get; init; }
    public bool RequiresConfidentiality { get; init; }
    public string? PreferredContactMethod { get; init; }
    public string? AdditionalContactInfo { get; init; }
    public IFormFile? Attachment { get; init; }
    public Guid? EmployeeId { get; init; }
    public Guid? BranchId { get; init; }
}

public record SubmitFeedbackRequestDto
{
    public string Title { get; init; } = string.Empty;
    public string? Description { get; init; }
    public Guid FeedbackTypeId { get; init; }
    public string FeedbackContent { get; init; } = string.Empty;
    public bool IsAnonymous { get; init; }
    public int? Rating { get; init; }
    public string? TargetDepartment { get; init; }
    public string? TargetPerson { get; init; }
    public string? SuggestedImprovement { get; init; }
    public bool ResponseRequired { get; init; }
    public IFormFile? Attachment { get; init; }
    public Guid? EmployeeId { get; init; }
    public Guid? BranchId { get; init; }
}

public record SubmitOvertimeRequestDto
{
    public string Title { get; init; } = string.Empty;
    public string? Description { get; init; }
    public Guid OvertimeTypeId { get; init; }
    public DateTime OvertimeDate { get; init; }
    public TimeSpan PlannedHours { get; init; }
    public string? ProjectCode { get; init; }
    public string? TaskDescription { get; init; }
    public IFormFile? Attachment { get; init; }
    public Guid? EmployeeId { get; init; }
    public Guid? BranchId { get; init; }
}
