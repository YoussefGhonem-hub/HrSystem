namespace HrSystem.Domain.Enums;

/// <summary>
/// D-20: a document the employee uploads for themselves waits for HR. Only an approved document is part of the
/// employee's record; documents HR uploads are approved from the start.
/// </summary>
public enum DocumentReviewStatus
{
    Approved = 0,
    Pending = 1,
    Rejected = 2
}
