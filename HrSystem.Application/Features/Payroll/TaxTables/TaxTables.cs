using ErrorOr;
using HrSystem.Domain.Entities.Payroll;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Payroll.TaxTables;

// MT-03 / PAY-01: the income tax bands, personal exemption and social insurance limits per country and year.
// They are shared reference data (no tenant), read by every organization's payroll, so only a platform admin
// writes them. A year is replaced as a whole: the old rows are soft-deleted and kept as history.

public class TaxBandDto
{
    public decimal From { get; set; }
    public decimal? To { get; set; }
    public decimal RatePercent { get; set; }

    /// <summary>Egypt Law 7/2024: above this annual taxable income the band no longer applies.</summary>
    public decimal? DropsAboveIncome { get; set; }
}

public class SocialInsuranceYearDto
{
    public decimal EmployeeRate { get; set; }
    public decimal EmployerRate { get; set; }
    public decimal MinMonthlyInsurableWage { get; set; }
    public decimal MaxMonthlyInsurableWage { get; set; }
    public bool IsActive { get; set; }
    public string? Description { get; set; }
}

public class TaxYearDto
{
    public Guid CountryId { get; set; }
    public string CountryCode { get; set; } = string.Empty;
    public string CountryNameEn { get; set; } = string.Empty;
    public string CountryNameAr { get; set; } = string.Empty;
    public int Year { get; set; }
    public decimal? AnnualPersonalExemption { get; set; }
    public bool IsActive { get; set; }
    public string? Description { get; set; }
    public List<TaxBandDto> Bands { get; set; } = new();
    public SocialInsuranceYearDto? SocialInsurance { get; set; }
}

public record GetTaxTablesQuery(Guid? CountryId = null, int? Year = null)
    : IRequest<ErrorOr<GenericResponse<List<TaxYearDto>>>>;

public class GetTaxTablesQueryHandler : IRequestHandler<GetTaxTablesQuery, ErrorOr<GenericResponse<List<TaxYearDto>>>>
{
    private readonly ApplicationDbContext _context;

    public GetTaxTablesQueryHandler(ApplicationDbContext context) => _context = context;

    public async Task<ErrorOr<GenericResponse<List<TaxYearDto>>>> Handle(GetTaxTablesQuery request, CancellationToken ct)
    {
        var bands = await _context.TaxBrackets.AsNoTracking()
            .Where(t => !t.IsDeleted && t.CountryId != null
                && (request.CountryId == null || t.CountryId == request.CountryId)
                && (request.Year == null || t.Year == request.Year))
            .ToListAsync(ct);
        var settings = await _context.TaxYearSettings.AsNoTracking()
            .Where(s => !s.IsDeleted
                && (request.CountryId == null || s.CountryId == request.CountryId)
                && (request.Year == null || s.Year == request.Year))
            .ToListAsync(ct);
        var rates = await _context.SocialInsuranceRates.AsNoTracking()
            .Where(r => !r.IsDeleted && r.CountryId != null
                && (request.CountryId == null || r.CountryId == request.CountryId)
                && (request.Year == null || r.Year == request.Year))
            .ToListAsync(ct);

        var keys = bands.Select(b => (Country: b.CountryId!.Value, b.Year))
            .Concat(settings.Select(s => (Country: s.CountryId, s.Year)))
            .Concat(rates.Select(r => (Country: r.CountryId!.Value, r.Year)))
            .Distinct()
            .ToList();

        var countryIds = keys.Select(k => k.Country).Distinct().ToList();
        var countries = await _context.Countries.AsNoTracking()
            .Where(c => countryIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, ct);

        var result = keys
            .Select(k =>
            {
                countries.TryGetValue(k.Country, out var country);
                var setting = settings.FirstOrDefault(s => s.CountryId == k.Country && s.Year == k.Year);
                var yearBands = bands.Where(b => b.CountryId == k.Country && b.Year == k.Year).OrderBy(b => b.MinIncome).ToList();
                var rate = rates.FirstOrDefault(r => r.CountryId == k.Country && r.Year == k.Year);
                return new TaxYearDto
                {
                    CountryId = k.Country,
                    CountryCode = country?.Code ?? "",
                    CountryNameEn = country?.NameEn ?? "",
                    CountryNameAr = country?.NameAr ?? "",
                    Year = k.Year,
                    AnnualPersonalExemption = setting?.AnnualPersonalExemption,
                    IsActive = setting?.IsActive ?? yearBands.Any(b => b.IsActive),
                    Description = setting?.Description ?? yearBands.FirstOrDefault()?.Description,
                    Bands = yearBands.Select(b => new TaxBandDto
                    {
                        From = b.MinIncome,
                        To = b.MaxIncome,
                        RatePercent = b.TaxRate,
                        DropsAboveIncome = b.DropsAboveIncome
                    }).ToList(),
                    SocialInsurance = rate == null ? null : new SocialInsuranceYearDto
                    {
                        EmployeeRate = rate.EmployeeRate,
                        EmployerRate = rate.EmployerRate,
                        MinMonthlyInsurableWage = rate.MinSalaryBase,
                        MaxMonthlyInsurableWage = rate.MaxSalaryBase,
                        IsActive = rate.IsActive,
                        Description = rate.Description
                    }
                };
            })
            .OrderBy(d => d.CountryCode)
            .ThenByDescending(d => d.Year)
            .ToList();

        return GenericResponse<List<TaxYearDto>>.SuccessResult(result, "Tax tables retrieved successfully");
    }
}

public record UpsertTaxYearCommand(
    Guid CountryId,
    int Year,
    decimal AnnualPersonalExemption,
    List<TaxBandDto> Bands,
    bool IsActive = true,
    string? Description = null
) : IRequest<ErrorOr<GenericResponse<TaxYearDto>>>;

public class UpsertTaxYearCommandHandler : IRequestHandler<UpsertTaxYearCommand, ErrorOr<GenericResponse<TaxYearDto>>>
{
    private readonly ApplicationDbContext _context;
    private readonly ISender _sender;

    public UpsertTaxYearCommandHandler(ApplicationDbContext context, ISender sender)
    {
        _context = context;
        _sender = sender;
    }

    public async Task<ErrorOr<GenericResponse<TaxYearDto>>> Handle(UpsertTaxYearCommand request, CancellationToken ct)
    {
        var errors = TaxTableRules.ValidateYear(request.Year)
            .Concat(TaxTableRules.ValidateBands(request.Bands))
            .ToList();
        if (request.AnnualPersonalExemption < 0)
            errors.Add(Error.Validation("TaxTable.Exemption", "The annual personal exemption cannot be negative."));
        if (errors.Count > 0)
            return errors;

        if (!await _context.Countries.AnyAsync(c => c.Id == request.CountryId && !c.IsDeleted, ct))
            return Error.NotFound("TaxTable.CountryNotFound", "Country not found.");

        var strategy = _context.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            _context.ChangeTracker.Clear();
            await using var transaction = await _context.Database.BeginTransactionAsync(ct);

            var oldBands = await _context.TaxBrackets
                .Where(t => !t.IsDeleted && t.CountryId == request.CountryId && t.Year == request.Year)
                .ToListAsync(ct);
            foreach (var band in oldBands)
                SoftDelete(band);

            var setting = await _context.TaxYearSettings
                .FirstOrDefaultAsync(s => !s.IsDeleted && s.CountryId == request.CountryId && s.Year == request.Year, ct);
            if (setting is null)
            {
                setting = new TaxYearSetting { CountryId = request.CountryId, Year = request.Year };
                _context.TaxYearSettings.Add(setting);
            }
            setting.AnnualPersonalExemption = request.AnnualPersonalExemption;
            setting.IsActive = request.IsActive;
            setting.Description = request.Description;
            setting.ModifiedDate = DateTimeOffset.UtcNow;

            // The deletes must reach the database before the inserts: the unique index is (country, year, from).
            await _context.SaveChangesAsync(ct);

            foreach (var band in request.Bands.OrderBy(b => b.From))
            {
                _context.TaxBrackets.Add(new TaxBracket
                {
                    CountryId = request.CountryId,
                    Year = request.Year,
                    MinIncome = band.From,
                    MaxIncome = band.To,
                    TaxRate = band.RatePercent,
                    DropsAboveIncome = band.DropsAboveIncome,
                    IsActive = request.IsActive,
                    Description = request.Description
                });
            }

            await _context.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        });

        return await ReadBackAsync(_sender, request.CountryId, request.Year, "Tax table saved", ct);
    }

    private static void SoftDelete(TaxBracket band)
    {
        band.IsDeleted = true;
        band.DeletedDate = DateTimeOffset.UtcNow;
        band.DeletedBy = HrSystem.Shared.CurrentUser.CurrentUser.Id;
    }

    internal static async Task<ErrorOr<GenericResponse<TaxYearDto>>> ReadBackAsync(
        ISender sender, Guid countryId, int year, string message, CancellationToken ct)
    {
        var read = await sender.Send(new GetTaxTablesQuery(countryId, year), ct);
        if (read.IsError)
            return read.Errors;
        return GenericResponse<TaxYearDto>.SuccessResult(read.Value.Data!.Single(), message);
    }
}

public record UpsertSocialInsuranceRateCommand(
    Guid CountryId,
    int Year,
    decimal EmployeeRate,
    decimal EmployerRate,
    decimal MinMonthlyInsurableWage,
    decimal MaxMonthlyInsurableWage,
    bool IsActive = true,
    string? Description = null
) : IRequest<ErrorOr<GenericResponse<TaxYearDto>>>;

public class UpsertSocialInsuranceRateCommandHandler
    : IRequestHandler<UpsertSocialInsuranceRateCommand, ErrorOr<GenericResponse<TaxYearDto>>>
{
    private readonly ApplicationDbContext _context;
    private readonly ISender _sender;

    public UpsertSocialInsuranceRateCommandHandler(ApplicationDbContext context, ISender sender)
    {
        _context = context;
        _sender = sender;
    }

    public async Task<ErrorOr<GenericResponse<TaxYearDto>>> Handle(UpsertSocialInsuranceRateCommand request, CancellationToken ct)
    {
        var errors = TaxTableRules.ValidateYear(request.Year).ToList();
        if (request.EmployeeRate is < 0 or > 100 || request.EmployerRate is < 0 or > 100)
            errors.Add(Error.Validation("SocialInsurance.Rate", "Rates must be between 0 and 100 percent."));
        if (request.MinMonthlyInsurableWage < 0 || request.MaxMonthlyInsurableWage < request.MinMonthlyInsurableWage)
            errors.Add(Error.Validation("SocialInsurance.Limits",
                "The insurable wage limits must be non-negative, and the maximum cannot be below the minimum."));
        if (errors.Count > 0)
            return errors;

        if (!await _context.Countries.AnyAsync(c => c.Id == request.CountryId && !c.IsDeleted, ct))
            return Error.NotFound("TaxTable.CountryNotFound", "Country not found.");

        var rate = await _context.SocialInsuranceRates
            .FirstOrDefaultAsync(r => !r.IsDeleted && r.CountryId == request.CountryId && r.Year == request.Year, ct);
        if (rate is null)
        {
            rate = new SocialInsuranceRate { CountryId = request.CountryId, Year = request.Year };
            _context.SocialInsuranceRates.Add(rate);
        }
        rate.EmployeeRate = request.EmployeeRate;
        rate.EmployerRate = request.EmployerRate;
        rate.MinSalaryBase = request.MinMonthlyInsurableWage;
        rate.MaxSalaryBase = request.MaxMonthlyInsurableWage;
        rate.IsActive = request.IsActive;
        rate.Description = request.Description;
        rate.ModifiedDate = DateTimeOffset.UtcNow;

        await _context.SaveChangesAsync(ct);

        return await UpsertTaxYearCommandHandler.ReadBackAsync(_sender, request.CountryId, request.Year,
            "Social insurance rates saved", ct);
    }
}

public static class TaxTableRules
{
    public static IEnumerable<Error> ValidateYear(int year)
    {
        if (year < 2000 || year > 2100)
            yield return Error.Validation("TaxTable.Year", "Year must be between 2000 and 2100.");
    }

    /// <summary>
    /// The bands must cover the whole income range with no gaps or overlaps: the first starts at 0, each starts
    /// where the previous one ends, and only the last one is open-ended.
    /// </summary>
    public static IEnumerable<Error> ValidateBands(IReadOnlyList<TaxBandDto>? bands)
    {
        if (bands is null || bands.Count == 0)
        {
            yield return Error.Validation("TaxTable.NoBands", "At least one tax band is required.");
            yield break;
        }

        var ordered = bands.OrderBy(b => b.From).ToList();
        if (ordered[0].From != 0)
            yield return Error.Validation("TaxTable.FirstBand", "The first band must start at 0.");

        for (int i = 0; i < ordered.Count; i++)
        {
            var band = ordered[i];
            var isLast = i == ordered.Count - 1;
            if (band.RatePercent is < 0 or > 100)
                yield return Error.Validation("TaxTable.Rate", $"Band {i + 1}: the rate must be between 0 and 100 percent.");
            if (band.DropsAboveIncome is <= 0)
                yield return Error.Validation("TaxTable.DropsAbove", $"Band {i + 1}: the drop-off income must be positive.");
            if (isLast && band.To.HasValue)
                yield return Error.Validation("TaxTable.LastBand", "The last band must be open-ended (no upper limit).");
            if (!isLast && !band.To.HasValue)
                yield return Error.Validation("TaxTable.OpenBand", $"Band {i + 1}: only the last band can be open-ended.");
            if (band.To.HasValue && band.To.Value <= band.From)
                yield return Error.Validation("TaxTable.Range", $"Band {i + 1}: the upper limit must be above the lower limit.");
            if (!isLast && band.To.HasValue && ordered[i + 1].From != band.To.Value)
                yield return Error.Validation("TaxTable.Gap", $"Band {i + 2} must start where band {i + 1} ends ({band.To.Value}).");
        }
    }
}
