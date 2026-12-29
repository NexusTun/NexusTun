using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NexusTun.Core;

// Only an authenticated update or validated rollback can consume a request.
// No endpoint, credentials, subscription or persistent startup preference.
public sealed record UpdateReconnect(string ProfileId, bool Tun, bool Gaming, bool KillSwitch = false, string SplitPolicy = "")
{
    private enum Mode { Proxy, Tun, Gaming }
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record Request([property: JsonRequired] string ProfileId, [property: JsonRequired] string Mode,
        [property: JsonRequired] bool KillSwitch, [property: JsonRequired] string SplitPolicy,
        [property: JsonRequired] long Created, [property: JsonRequired] string Digest);

    internal static UpdateReconnect? Create(bool optedIn, string? activeId, bool tun, bool gaming,
        bool killSwitch = false, string splitPolicy = "") =>
        optedIn && !string.IsNullOrWhiteSpace(activeId) && activeId.Length <= 512 && !activeId.Any(char.IsControl) && (!gaming || tun) &&
        (!killSwitch || tun && !gaming && splitPolicy == "") &&
        (splitPolicy == "" || tun && splitPolicy is { Length: 64 } && splitPolicy.All(char.IsAsciiHexDigit))
            ? new(activeId, tun, gaming, killSwitch, splitPolicy) : null;

    private static string Seal(string work, string profileId, string mode, bool killSwitch, string splitPolicy, long created) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            Session = Path.TrimEndingDirectorySeparator(Path.GetFullPath(work)).ToUpperInvariant(),
            profileId, mode, killSwitch, splitPolicy, created
        }))));

    internal void Save(string work)
    {
        if (Create(true, ProfileId, Tun, Gaming, KillSwitch, SplitPolicy) == null) throw new InvalidDataException("Invalid reconnect request.");
        var mode = (Gaming ? Mode.Gaming : Tun ? Mode.Tun : Mode.Proxy).ToString();
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        UpdateLedger.WriteNew(Path.Combine(work, "reconnect.json"), new Request(ProfileId, mode, KillSwitch, SplitPolicy,
            now, Seal(work, ProfileId, mode, KillSwitch, SplitPolicy, now)));
    }

    internal static UpdateReconnect? Take(string work, bool committed)
    {
        if (!committed) return null;
        var path = Path.Combine(work, "reconnect.json");
        try
        {
            if (!UpdateFiles.Exists(path) || new FileInfo(path).Length > 4096) return null;
            var bytes = File.ReadAllBytes(path);
            File.Delete(path);
            var request = JsonSerializer.Deserialize<Request>(bytes);
            if (request == null || request.Mode is not ("Proxy" or "Tun" or "Gaming") ||
                request.Created < 0 || DateTimeOffset.UtcNow.ToUnixTimeSeconds() - request.Created is < 0 or > 1800 ||
                request.Digest != Seal(work, request.ProfileId, request.Mode, request.KillSwitch, request.SplitPolicy, request.Created)) return null;
            return Create(true, request.ProfileId, request.Mode != "Proxy", request.Mode == "Gaming",
                request.KillSwitch, request.SplitPolicy);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            return null;
        }
    }
}
