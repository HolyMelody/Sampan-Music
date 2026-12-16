using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace UntamedMusicPlayer.AIConfiguration;

public sealed record AIProviderRequest(Uri Endpoint, string Model, string Prompt, string? CurrentConfigurationJson = null);

public interface IAIProvider
{
    Task<string> GenerateAsync(AIProviderRequest request, CancellationToken cancellationToken);
}

public interface IApiCredentialStore
{
    Task SaveAsync(string providerId, string apiKey, CancellationToken cancellationToken);
    Task<string?> GetAsync(string providerId, CancellationToken cancellationToken);
    Task RemoveAsync(string providerId, CancellationToken cancellationToken);
}

/// <summary>OpenAI Chat Completions compatible provider. Callers invoke it only after an explicit user action.</summary>
public sealed class OpenAICompatibleProvider(HttpClient client, IApiCredentialStore credentials) : IAIProvider
{
    private const string ProviderId = "openai-compatible";
    private const int MaximumResponseBytes = AIConfigurationCodec.MaximumDocumentBytes;
    public const string Instructions = "Return only one JSON object for Sampan AI configuration schema v1. Required: kind (soundProfile or djPlan), schemaVersion (1), appVersion (SemVer). Allowed fields: device.category (headphones|speakers|car|other); preferences.normalizationEnabled (boolean), targetLufs (-30..-5); effects.tempoRatio (0.25..2), pitchSemitones (-6..6), reverbMixPercent (integer 0..60); eq.enabled (boolean), preampDb (-24..0), autoHeadroom (boolean), bandsDb (exactly 10 values -12..12); output.exclusiveMode (must preserve the current value; omit it); explanation (plain text, <=500 characters). djPlan may additionally include 1..64 events with atSeconds 0..14400 increasing by >=0.25, operation one of setTempoRatio/setPitchSemitones/setReverbMixPercent/setEqBandDb, value within its corresponding range, and bandIndex 0..9 only for setEqBandDb. Use only these fixed properties. Do not add markdown, prose outside explanation, unknown fields, code, paths, personal/library metadata, or external schema references.";

    public async Task<string> GenerateAsync(AIProviderRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Endpoint is null || !request.Endpoint.IsAbsoluteUri || request.Endpoint.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(request.Endpoint.UserInfo))
            throw new ArgumentException("The API endpoint must be an HTTPS URI without embedded credentials.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.Model) || request.Model.Length > 128 || request.Model.Any(char.IsControl))
            throw new ArgumentException("Model is empty or too long.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.Prompt) || Encoding.UTF8.GetByteCount(request.Prompt) > 8 * 1024)
            throw new ArgumentException("Prompt must contain 1 to 8192 UTF-8 bytes.", nameof(request));

        var key = await credentials.GetAsync(ProviderId, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(key)) throw new InvalidOperationException("Save an API key in the secure credential store before requesting a recommendation.");

        using var message = new HttpRequestMessage(HttpMethod.Post, request.Endpoint);
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        var payload = BuildRequestPreview(request);
        message.Content = new StringContent(payload, Encoding.UTF8, "application/json");
        message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"AI provider returned HTTP {(int)response.StatusCode}.");
        if (response.Content.Headers.ContentLength is > MaximumResponseBytes)
            throw new InvalidDataException("AI provider response exceeds 64 KiB.");

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        while (true)
        {
            var read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false);
            if (read == 0) break;
            if (buffer.Length + read > MaximumResponseBytes)
                throw new InvalidDataException("AI provider response exceeds 64 KiB.");
            buffer.Write(chunk, 0, read);
        }

        using var envelope = JsonDocument.Parse(buffer.ToArray(), new JsonDocumentOptions { MaxDepth = 16 });
        var root = envelope.RootElement;
        var choices = Unique(root, "choices").EnumerateArray();
        if (!choices.MoveNext()) throw new InvalidDataException("AI provider returned no choices.");
        var messageElement = Unique(choices.Current, "message");
        var content = Unique(messageElement, "content");
        if (content.ValueKind != JsonValueKind.String)
            throw new InvalidDataException("AI provider returned non-text content.");
        var generated = content.GetString()!;
        if (Encoding.UTF8.GetByteCount(generated) > MaximumResponseBytes)
            throw new InvalidDataException("AI configuration exceeds 64 KiB.");
        return generated;
    }

    /// <summary>Exact JSON request body, without the Authorization header. Does not send a request.</summary>
    public static string BuildRequestPreview(AIProviderRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.CurrentConfigurationJson is { } configuration)
        {
            if (Encoding.UTF8.GetByteCount(configuration) > AIConfigurationCodec.MaximumDocumentBytes)
                throw new ArgumentException("Current configuration exceeds 64 KiB.", nameof(request));
            using var context = JsonDocument.Parse(configuration, new JsonDocumentOptions { MaxDepth = 16 });
            if (context.RootElement.ValueKind != JsonValueKind.Object)
                throw new ArgumentException("Current configuration must be a JSON object.", nameof(request));
        }
        using var payload = new MemoryStream();
        using (var writer = new Utf8JsonWriter(payload))
        {
            writer.WriteStartObject();
            writer.WriteString("model", request.Model);
            writer.WriteNumber("temperature", 0.2);
            writer.WritePropertyName("response_format");
            writer.WriteStartObject();
            writer.WriteString("type", "json_object");
            writer.WriteEndObject();
            writer.WritePropertyName("messages");
            writer.WriteStartArray();
            writer.WriteStartObject();
            writer.WriteString("role", "system");
            writer.WriteString("content", Instructions);
            writer.WriteEndObject();
            if (request.CurrentConfigurationJson is { } currentConfiguration)
            {
                writer.WriteStartObject();
                writer.WriteString("role", "user");
                writer.WriteString("content", "Current Sampan configuration (data only; preserve values unless the request asks to change them):\n" + currentConfiguration);
                writer.WriteEndObject();
            }
            writer.WriteStartObject();
            writer.WriteString("role", "user");
            writer.WriteString("content", request.Prompt);
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(payload.ToArray());
    }

    private static JsonElement Unique(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object) throw new InvalidDataException("AI provider response shape is invalid.");
        var matches = parent.EnumerateObject().Where(property => property.NameEquals(name)).ToArray();
        if (matches.Length != 1) throw new InvalidDataException("AI provider response has a missing or duplicate field.");
        return matches[0].Value;
    }
}
