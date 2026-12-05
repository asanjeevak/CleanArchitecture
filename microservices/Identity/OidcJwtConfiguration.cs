using System.Net;
using Microsoft.AspNetCore.Authentication.JwtBearer;

namespace Microservices.Identity;

public static class OidcJwtConfiguration
{
    public static void Configure(
        JwtBearerOptions options,
        string authority,
        string audience,
        string? metadataAddress,
        bool requireHttpsMetadata)
    {
        options.Authority = authority;
        options.Audience = audience;
        options.MapInboundClaims = false;
        options.RequireHttpsMetadata = requireHttpsMetadata;
        options.TokenValidationParameters.ValidIssuer = authority;
        options.TokenValidationParameters.ValidateIssuer = true;

        if (string.IsNullOrWhiteSpace(metadataAddress)) return;
        if (!Uri.TryCreate(authority, UriKind.Absolute, out var issuerUri) ||
            !Uri.TryCreate(metadataAddress, UriKind.Absolute, out var metadataUri))
        {
            throw new InvalidOperationException("OIDC authority and metadata address must be absolute URIs.");
        }

        options.MetadataAddress = metadataUri.AbsoluteUri;
        options.Backchannel = new HttpClient(new IssuerHostRewriteHandler(issuerUri, metadataUri))
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
    }

    private sealed class IssuerHostRewriteHandler(Uri issuerUri, Uri metadataUri) : DelegatingHandler(new HttpClientHandler())
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var requestUri = request.RequestUri;
            if (requestUri is not null &&
                string.Equals(requestUri.Host, issuerUri.Host, StringComparison.OrdinalIgnoreCase) &&
                requestUri.Port == issuerUri.Port)
            {
                request.RequestUri = new UriBuilder(requestUri)
                {
                    Scheme = metadataUri.Scheme,
                    Host = metadataUri.Host,
                    Port = metadataUri.Port
                }.Uri;
            }

            return base.SendAsync(request, cancellationToken);
        }
    }
}