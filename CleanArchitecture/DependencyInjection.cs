using CleanArchitecture.Application;
using CleanArchitecture.Infrastructure;
using CleanArchitecture.Infrastructure.Options;
using CleanArchitecture.Api.Authentication;
using CleanArchitecture.Api.ExceptionHandling;
using CleanArchitecture.Api.Health;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
namespace CleanArchitecture.Api
{
    public static class DependencyInjection
    {
        public static IServiceCollection AddAppDI(this IServiceCollection services, IConfiguration configuration)
        {
            services.AddOptions<ConnectionStringOptions>()
                .Bind(configuration.GetSection(ConnectionStringOptions.SectionName))
                .Validate(options => !string.IsNullOrWhiteSpace(options.DefaultConnection),
                    "The ConnectionStrings:DefaultConnection setting is required.")
                .ValidateOnStart();

            services.AddApplicationDI();
            services.AddInfrastructureDI(configuration);
            services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                .AddJwtBearer(options =>
                {
                    options.Authority = configuration["Authentication:Authority"];
                    options.Audience = configuration["Authentication:Audience"];
                    var metadataAddress = configuration["Authentication:MetadataAddress"];
                    if (!string.IsNullOrWhiteSpace(metadataAddress))
                    {
                        options.MetadataAddress = metadataAddress;
                        if (!Uri.TryCreate(options.Authority, UriKind.Absolute, out var issuerUri) ||
                            !Uri.TryCreate(metadataAddress, UriKind.Absolute, out var metadataUri))
                        {
                            throw new InvalidOperationException("OIDC authority and metadata address must be absolute URIs.");
                        }

                        options.Backchannel = new HttpClient(new OidcIssuerBackchannelHandler(issuerUri, metadataUri))
                        {
                            Timeout = TimeSpan.FromSeconds(30)
                        };
                    }
                    options.MapInboundClaims = false;
                    options.RequireHttpsMetadata = !configuration.GetValue<bool>("Authentication:AllowInsecureMetadata");
                });
            services.AddAuthorization(options =>
            {
                options.FallbackPolicy = options.DefaultPolicy;
                foreach (var scope in new[]
                         {
                             "customers.read", "customers.write", "catalog.read", "catalog.write",
                             "orders.read", "orders.write"
                         })
                {
                    options.AddPolicy(scope, policy => policy
                        .RequireAuthenticatedUser()
                        .RequireAssertion(context => context.User
                            .FindAll("scope").Concat(context.User.FindAll("scp"))
                            .SelectMany(claim => claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                            .Select(value => value[(value.LastIndexOf('/') + 1)..])
                            .Contains(scope, StringComparer.Ordinal)));
                }
            });
            services.AddProblemDetails();
            services.AddExceptionHandler<DomainExceptionHandler>();
            services.AddHealthChecks()
                .AddCheck<DatabaseHealthCheck>("database", tags: ["ready"]);
            return services;
        }
    }
}
