using System.Text.Json;

namespace Halcyon.Core;

/// <summary>The connection as Chromium sees it (CDP Security.visibleSecurityStateChanged).</summary>
public sealed record SecurityDetails(string State, string? Subject, string? Issuer, DateTime? ValidTo, string? Protocol, bool CertificateError)
{
    public static SecurityDetails? Parse(string json)
    {
        try
        {
            var s = JsonDocument.Parse(json).RootElement.GetProperty("visibleSecurityState");
            var state = s.GetProperty("securityState").GetString() ?? "unknown";
            if (!s.TryGetProperty("certificateSecurityState", out var c) || c.ValueKind != JsonValueKind.Object)
                return new SecurityDetails(state, null, null, null, null, false);
            string? Text(string name) => c.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            DateTime? validTo = c.TryGetProperty("validTo", out var vt) && vt.TryGetDouble(out var secs)
                ? DateTimeOffset.FromUnixTimeSeconds((long)secs).LocalDateTime : null;
            var error = c.TryGetProperty("certificateHasWeakSignature", out var weak) && weak.ValueKind == JsonValueKind.True
                        || Text("certificateNetworkError") is { Length: > 0 };
            return new SecurityDetails(state, Text("subjectName"), Text("issuer"), validTo, Text("protocol"), error);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }
}
