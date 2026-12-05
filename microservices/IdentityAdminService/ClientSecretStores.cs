using System.Security.Cryptography;
using System.Text;
using Amazon;
using Amazon.SecretsManager;
using Amazon.SecretsManager.Model;
using Azure.Identity;
using Azure.Security.KeyVault.Secrets;

namespace Microservices.IdentityAdminService;

public sealed class AwsSecretsManagerClientSecretStore : IClientSecretStore, IDisposable
{
    private readonly IAmazonSecretsManager _client;
    private readonly string _namePrefix;

    public AwsSecretsManagerClientSecretStore(IConfiguration configuration)
    {
        _namePrefix = (configuration["SecretStore:Aws:NamePrefix"] ?? "cleanarchitecture").Trim('/');
        if (string.IsNullOrWhiteSpace(_namePrefix)) throw new InvalidOperationException("AWS secret name prefix is required.");
        var region = configuration["SecretStore:Aws:Region"];
        _client = string.IsNullOrWhiteSpace(region)
            ? new AmazonSecretsManagerClient()
            : new AmazonSecretsManagerClient(RegionEndpoint.GetBySystemName(region));
    }

    public bool IsConfigured => true;

    public string GetReference(string clientId) => $"aws-secretsmanager:{GetSecretName(clientId)}";

    public async Task StoreAsync(string clientId, string secret, CancellationToken cancellationToken)
    {
        var name = GetSecretName(clientId);
        try
        {
            await _client.CreateSecretAsync(new CreateSecretRequest { Name = name, SecretString = secret }, cancellationToken);
        }
        catch (ResourceExistsException)
        {
            await _client.PutSecretValueAsync(new PutSecretValueRequest { SecretId = name, SecretString = secret }, cancellationToken);
        }
    }

    public void Dispose() => _client.Dispose();

    private string GetSecretName(string clientId) => $"{_namePrefix}/clients/{clientId}";
}

public sealed class AzureKeyVaultClientSecretStore : IClientSecretStore
{
    private readonly SecretClient _client;
    private readonly string _vaultUri;

    public AzureKeyVaultClientSecretStore(IConfiguration configuration)
    {
        _vaultUri = configuration["SecretStore:AzureKeyVault:VaultUri"]
            ?? throw new InvalidOperationException("Azure Key Vault URI is required.");
        if (!Uri.TryCreate(_vaultUri, UriKind.Absolute, out var vaultUri) || vaultUri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("Azure Key Vault URI must use HTTPS.");
        _client = new SecretClient(vaultUri, new DefaultAzureCredential());
    }

    public bool IsConfigured => true;

    public string GetReference(string clientId) => $"azure-key-vault:{_vaultUri.TrimEnd('/')}/secrets/{GetSecretName(clientId)}";

    public async Task StoreAsync(string clientId, string secret, CancellationToken cancellationToken)
    {
        await _client.SetSecretAsync(GetSecretName(clientId), secret, cancellationToken);
    }

    private static string GetSecretName(string clientId)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(clientId))).ToLowerInvariant();
        return $"cleanarchitecture-client-{hash}";
    }
}