using FluentValidation;
using HrSystem.Application.Common.Behaviors;
using HrSystem.Application.Common.Mappings;
using Mapster;
using MapsterMapper;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using System.Reflection;
using HrSystem.Infrustructure;

namespace HrSystem.Application;

public static class ServicesRegistrationExtensions
{
    public static IServiceCollection AddApplicationServices(this IServiceCollection services)
    {
        services.AddValidatorsFromAssembly(Assembly.GetExecutingAssembly());
        services.AddTransient(typeof(IPipelineBehavior<,>), typeof(PageSizeLimitBehavior<,>));
        services.AddTransient(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));
        services.AddTransient(typeof(IPipelineBehavior<,>), typeof(FileUploadBehavior<,>)); // P9: SEC-29
        services.AddSingleton<Storage.AWS3.Services.IStorageKeyPrefix, Common.Files.TenantStorageKeyPrefix>(); // P9: MT-12
        services.AddMediatR(cfg => cfg.RegisterServicesFromAssemblies(Assembly.GetExecutingAssembly()));
        TypeAdapterConfig.GlobalSettings.Default.PreserveReference(true);
        MappingConfig.Register(TypeAdapterConfig.GlobalSettings);
        services.AddSingleton(TypeAdapterConfig.GlobalSettings);
        services.AddScoped<IMapper, ServiceMapper>();
        services.AddScoped<Features.Auth.Common.IAuthSessionService, Features.Auth.Common.AuthSessionService>();
        services.AddScoped<Features.Employees.Common.IEmployeeStatusService, Features.Employees.Common.EmployeeStatusService>();
        services.AddScoped<Features.Payroll.EndOfService.FinalSettlementService>(); // EMP-17
        services.AddScoped<Features.Users.Common.IUserAccountService, Features.Users.Common.UserAccountService>();
        services.AddScoped<Features.EmployeeRequests.Common.RequestSubmitter>();
        services.AddSingleton<Common.Time.IClock, Common.Time.SystemClock>(); // ATT-01
        services.AddScoped<Features.Attendance.Common.AttendancePunchRecorder>();
        services.AddScoped<Common.Notifications.RequestNotifications>(); // P12
        // P12: background jobs (scheduled by Hangfire in the API; tests call them directly).
        services.AddScoped<BackgroundJobs.TenantJobRunner>();
        services.AddScoped<BackgroundJobs.ScheduledJobs>();
        services.AddScoped<BackgroundJobs.AttendanceJob>();
        services.AddScoped<BackgroundJobs.ProbationJob>();
        services.AddScoped<BackgroundJobs.LeaveAllocationJob>();
        services.AddScoped<BackgroundJobs.BillingJob>();
        services.AddMemoryCache();
        services.AddScoped<Common.Billing.IBillingCalculator, Common.Billing.BillingCalculator>(); // ORG-10/11
        services.AddScoped<Features.Organizations.Common.IOrganizationEntitlements, Features.Organizations.Common.OrganizationEntitlements>(); // ORG-04/05/06
        services.AddScoped<Features.Organizations.Common.IStructureRules, Features.Organizations.Common.StructureRules>(); // P9: DATA-11, STR-03/04

        // REQ-01 / REQ-02: side effects of each request type in the single approval workflow.
        services.AddScoped<Features.EmployeeRequests.Common.Approval.IRequestTypeHandler, Features.EmployeeRequests.Common.Approval.VacationRequestHandler>();
        services.AddScoped<Features.EmployeeRequests.Common.Approval.IRequestTypeHandler, Features.EmployeeRequests.Common.Approval.PermissionRequestHandler>();
        services.AddScoped<Features.EmployeeRequests.Common.Approval.IRequestTypeHandler, Features.EmployeeRequests.Common.Approval.OvertimeRequestHandler>();
        services.AddScoped<Features.EmployeeRequests.Common.Approval.IRequestTypeHandler, Features.EmployeeRequests.Common.Approval.PersonalRequestHandler>();
        services.AddScoped<Features.EmployeeRequests.Common.Approval.IRequestTypeHandler, Features.EmployeeRequests.Common.Approval.TrainingRequestHandler>();
        services.AddScoped<Features.EmployeeRequests.Common.Approval.IRequestTypeHandler, Features.EmployeeRequests.Common.Approval.FeedbackRequestHandler>();
        services.AddScoped<Features.EmployeeRequests.Common.Approval.IRequestTypeHandler, Features.EmployeeRequests.Common.Approval.AttendanceCorrectionRequestHandler>();


        return services;
    }
}