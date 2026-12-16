using Windows.Security.Credentials;

namespace UntamedMusicPlayer.AIConfiguration;

/// <summary>Stores provider secrets in Windows Credential Locker, never in ordinary app settings.</summary>
public sealed class WindowsCredentialApiCredentialStore : IApiCredentialStore
{
    private const string Resource = "SampanMusic.AIProvider";
    private static readonly HashSet<string> SupportedProviders = ["openai-compatible"];

    public Task SaveAsync(string providerId, string apiKey, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateProvider(providerId);
        if (string.IsNullOrWhiteSpace(apiKey) || apiKey.Length > 4096 || apiKey.Any(char.IsControl))
            throw new ArgumentException("API key is empty or too long.", nameof(apiKey));
        var vault = new PasswordVault();
        PasswordCredential? existing = null;
        try
        {
            existing = vault.Retrieve(Resource, providerId);
            existing.RetrievePassword();
        }
        catch (Exception ex) when (IsCredentialMissing(ex)) { }
        if (existing is not null) vault.Remove(existing);
        try { vault.Add(new PasswordCredential(Resource, providerId, apiKey)); }
        catch (Exception saveError)
        {
            if (existing is not null)
            {
                try { vault.Add(existing); }
                catch (Exception restoreError)
                {
                    throw new AggregateException("Saving the API key failed and restoring the previous credential also failed.", saveError, restoreError);
                }
            }
            throw;
        }
        return Task.CompletedTask;
    }

    public Task<string?> GetAsync(string providerId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateProvider(providerId);
        try
        {
            var credential = new PasswordVault().Retrieve(Resource, providerId);
            credential.RetrievePassword();
            return Task.FromResult<string?>(credential.Password);
        }
        catch (Exception ex) when (IsCredentialMissing(ex))
        {
            return Task.FromResult<string?>(null);
        }
    }

    public Task RemoveAsync(string providerId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateProvider(providerId);
        var vault = new PasswordVault();
        try { vault.Remove(vault.Retrieve(Resource, providerId)); }
        catch (Exception ex) when (IsCredentialMissing(ex)) { }
        return Task.CompletedTask;
    }

    private static bool IsCredentialMissing(Exception exception) => exception.HResult == unchecked((int)0x80070490);

    private static void ValidateProvider(string providerId)
    {
        if (!SupportedProviders.Contains(providerId))
            throw new ArgumentOutOfRangeException(nameof(providerId));
    }
}
