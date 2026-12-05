namespace CleanArchitecture.Api.Authentication;

public sealed class OidcIssuerBackchannelHandler(Uri issuerUri, Uri metadataUri) : DelegatingHandler(new HttpClientHandler())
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