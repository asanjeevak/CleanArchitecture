using CleanArchitecture.Application;
using CleanArchitecture.Infrastructure;
namespace CleanArchitecture.Api
{
    public static class DependencyInjection
    {
        public static IServiceCollection AddAppDI(this IServiceCollection services)
        {
            services.AddApplicationDI()
                .AddInfrastrectureDI();
            return services;
        }
    }
}
