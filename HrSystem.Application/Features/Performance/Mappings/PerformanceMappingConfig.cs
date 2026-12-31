using HrSystem.Application.Features.Performance.KPIs.Common;
using HrSystem.Application.Features.Performance.KPIs.Queries.GetKPIsList;
using HrSystem.Domain.Entities.Performance;
using Mapster;

namespace HrSystem.Application.Features.Performance.Mappings;

/// <summary>KPI mappings. Goals and reviews map by hand (P11), with what the caller may do.</summary>
public class PerformanceMappingConfig : IRegister
{
    public void Register(TypeAdapterConfig config)
    {
        config.NewConfig<KPI, KPIDto>()
            .Map(dest => dest.JobTitleEn, src => src.JobTitle != null ? src.JobTitle.TitleEn : null)
            .Map(dest => dest.JobTitleAr, src => src.JobTitle != null ? src.JobTitle.TitleAr : null)
            .Map(dest => dest.DepartmentNameEn, src => src.Department != null ? src.Department.NameEn : null)
            .Map(dest => dest.DepartmentNameAr, src => src.Department != null ? src.Department.NameAr : null);

        config.NewConfig<KPI, KPIListDto>()
            .Map(dest => dest.JobTitleEn, src => src.JobTitle != null ? src.JobTitle.TitleEn : null)
            .Map(dest => dest.JobTitleAr, src => src.JobTitle != null ? src.JobTitle.TitleAr : null)
            .Map(dest => dest.DepartmentNameEn, src => src.Department != null ? src.Department.NameEn : null)
            .Map(dest => dest.DepartmentNameAr, src => src.Department != null ? src.Department.NameAr : null);
    }
}
