namespace HrSystem.Application.Features.Performance.Goals;

public sealed record GoalMilestoneDto
{
    public Guid Id { get; init; }
    public Guid GoalId { get; init; }
    public string TitleAr { get; init; } = string.Empty;
    public string TitleEn { get; init; } = string.Empty;
    public DateTime DueDate { get; init; }
    public bool IsCompleted { get; init; }
    public DateTime? CompletionDate { get; init; }
    public string? Notes { get; init; }
}

public sealed record GoalDto
{
    public Guid Id { get; init; }
    public Guid EmployeeId { get; init; }
    public string EmployeeName { get; init; } = string.Empty;
    public string EmployeeNameAr { get; init; } = string.Empty;
    public string? EmployeeCode { get; init; }
    public string TitleAr { get; init; } = string.Empty;
    public string TitleEn { get; init; } = string.Empty;
    public string? DescriptionAr { get; init; }
    public string? DescriptionEn { get; init; }
    public DateTime StartDate { get; init; }
    public DateTime TargetDate { get; init; }
    public DateTime? CompletionDate { get; init; }
    public Guid StatusId { get; init; }
    public string StatusNameEn { get; init; } = string.Empty;
    public string StatusNameAr { get; init; } = string.Empty;
    public int Progress { get; init; }
    public Guid PriorityId { get; init; }
    public string PriorityNameEn { get; init; } = string.Empty;
    public string PriorityNameAr { get; init; } = string.Empty;
    /// <summary>The employee record of the manager or HR user who set the goal.</summary>
    public Guid? AssignedBy { get; init; }
    public string? AssignedByName { get; init; }
    public string? CompletionNotes { get; init; }
    public int MilestonesCount { get; init; }
    public int MilestonesCompleted { get; init; }
    /// <summary>The caller may edit or delete the goal and its milestones.</summary>
    public bool CanManage { get; init; }
    /// <summary>The caller may update progress (the employee themselves, or a manager).</summary>
    public bool CanUpdateProgress { get; init; }
    public IReadOnlyList<GoalMilestoneDto> Milestones { get; init; } = Array.Empty<GoalMilestoneDto>();
}
