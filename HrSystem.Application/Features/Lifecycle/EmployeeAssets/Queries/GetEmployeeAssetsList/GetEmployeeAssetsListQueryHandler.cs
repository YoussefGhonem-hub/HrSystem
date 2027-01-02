using ErrorOr;
using HrSystem.Application.Common.PaginatedList;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using HrSystem.Application.Common.Extensions;
using Storage.AWS3.Services;

namespace HrSystem.Application.Features.Lifecycle.EmployeeAssets.Queries.GetEmployeeAssetsList;

public class GetEmployeeAssetsListQueryHandler : IRequestHandler<GetEmployeeAssetsListQuery, ErrorOr<GenericResponse<PagedResult<EmployeeAssetListDto>>>>
{
    private readonly ApplicationDbContext _context;
    private readonly IStorageService _storageService;

    public GetEmployeeAssetsListQueryHandler(ApplicationDbContext context, IStorageService storageService)
    {
        _context = context;
        _storageService = storageService;
    }

    public async Task<ErrorOr<GenericResponse<PagedResult<EmployeeAssetListDto>>>> Handle(
        GetEmployeeAssetsListQuery request,
        CancellationToken cancellationToken)
    {
        var query = _context.EmployeeAssets.ApplyBranchScope()
            .Include(a => a.Employee)
            .AsQueryable();

        // STR-05: a department manager sees the assets of the employees they may read (their department, their
        // direct reports), not the whole branch. HR staff keep the branch or company.
        var visibleEmployees = await HrSystem.Application.Common.Security.EmployeeScope.ApplyAsync(_context.Employees, _context, cancellationToken);
        query = query.Where(a => visibleEmployees.Any(e => e.Id == a.EmployeeId));

        query = query.ApplyFilters(
            request.EmployeeId,
            request.AssetType,
            request.IsReturned,
            request.AssignedDateFrom,
            request.AssignedDateTo);

        var totalCount = await query.CountAsync(cancellationToken);

        query = query.ApplySorting(request.SortBy, request.IsDescending);
        query = query.ApplyPaging(request.PageNumber, request.PageSize);

        var assets = await query.ToListAsync(cancellationToken);

        var dtos = await assets.Select(a => new EmployeeAssetListDto
        {
            Id = a.Id,
            EmployeeId = a.EmployeeId,
            EmployeeName = a.Employee?.FullNameEn ?? string.Empty,
            AssetType = a.AssetType,
            AssetName = a.AssetName,
            SerialNumber = a.SerialNumber,
            AssignedDate = a.AssignedDate,
            ReturnDate = a.ReturnDate,
            IsReturned = a.IsReturned,
            Value = a.Value,
            Condition = a.Condition,
            ImageUrl = a.ImageUrl
        }).WithImageLinksAsync(_storageService, cancellationToken);

        var pagedResult = new PagedResult<EmployeeAssetListDto>
        {
            Items = dtos,
            PageNumber = request.PageNumber,
            PageSize = request.PageSize,
            TotalCount = totalCount,
            TotalPages = (int)Math.Ceiling(totalCount / (double)request.PageSize)
        };

        return new GenericResponse<PagedResult<EmployeeAssetListDto>>
        {
            Success = true,
            Data = pagedResult
        };
    }
}
