namespace Microservices.IdentityAdminService;

public interface IClientSecretStore
{
    bool IsConfigured { get; }

    string GetReference(string clientId);

    Task StoreAsync(string clientId, string secret, CancellationToken cancellationToken);
}

public sealed class UnconfiguredClientSecretStore : IClientSecretStore
{
    public bool IsConfigured => false;

    public string GetReference(string clientId) => throw new ClientSecretStoreUnavailableException();

    public Task StoreAsync(string clientId, string secret, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("No server-side client secret store is configured.");
}

public sealed class ClientSecretStoreUnavailableException : Exception { }

public sealed class ClientProvisioningService(KeycloakAdminClient keycloak, IClientSecretStore secretStore)
{
    public async Task<IdentityClientCreated> CreateAsync(CreateIdentityClientRequest request, CancellationToken cancellationToken)
    {
        if (request.Template == IdentityClientTemplate.PublicPkce)
        {
            var client = await keycloak.CreatePublicPkceClientAsync(request.ClientId, request.RedirectUris ?? [], cancellationToken);
            return new IdentityClientCreated(client, null);
        }

        if (!secretStore.IsConfigured) throw new ClientSecretStoreUnavailableException();

        var (confidentialClient, secret) = await keycloak.CreateConfidentialServiceClientAsync(request.ClientId, cancellationToken);
        try
        {
            var secretReference = secretStore.GetReference(confidentialClient.ClientId);
            await secretStore.StoreAsync(confidentialClient.ClientId, secret, cancellationToken);
            return new IdentityClientCreated(confidentialClient, secretReference);
        }
        catch (ClientSecretStoreUnavailableException)
        {
            await RemoveClientAsync(confidentialClient.ClientId);
            throw;
        }
        catch (OperationCanceledException)
        {
            await RemoveClientAsync(confidentialClient.ClientId);
            throw;
        }
        catch
        {
            await RemoveClientAsync(confidentialClient.ClientId);
            throw new ClientSecretStoreUnavailableException();
        }
    }

    private async Task RemoveClientAsync(string clientId)
    {
        try
        {
            await keycloak.DeleteClientAsync(clientId, CancellationToken.None);
        }
        catch (KeycloakAdminException)
        {
        }
    }
}