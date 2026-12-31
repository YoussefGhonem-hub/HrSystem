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
        services.AddMediatR(cfg => cfg.RegisterServicesFromAssemblies(Assembly.GetExecutingAssembly()));
        TypeAdapterConfig.GlobalSettings.Default.PreserveReference(true);
        MappingConfig.Register(TypeAdapterConfig.GlobalSettings);
        services.AddSingleton(TypeAdapterConfig.GlobalSettings);
        services.AddScoped<IMapper, ServiceMapper>();
        services.AddScoped<Features.Auth.Common.IAuthSessionService, Features.Auth.Common.AuthSessionService>();
        services.AddScoped<Features.Employees.Common.IEmployeeStatusService, Features.Employees.Common.EmployeeStatusService>();
        services.AddScoped<Features.Users.Common.IUserAccountService, Features.Users.Common.UserAccountService>();


        return services;
    }
}