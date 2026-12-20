using System.Text.Json;

namespace DualAudio.Windows.DeviceManager;

public sealed class DeviceProfileStore
{
    private readonly string _path;
    private readonly object _gate = new();
    private readonly Dictionary<string, DeviceProfile> _profiles = new(StringComparer.OrdinalIgnoreCase);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public DeviceProfileStore(string path)
    {
        _path = path ?? throw new ArgumentNullException(nameof(path));
    }

    public static string GetDefaultPath()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(root, "DualAudio", "device-profiles.json");
    }

    public void Load()
    {
        lock (_gate)
        {
            _profiles.Clear();
            if (!File.Exists(_path)) return;
            var json = File.ReadAllText(_path);
            var items = JsonSerializer.Deserialize<List<DeviceProfile>>(json, JsonOptions);
            if (items is null) return;
            foreach (var p in items)
            {
                if (string.IsNullOrWhiteSpace(p.EndpointId)) continue;
                _profiles[p.EndpointId] = Normalize(p);
            }
        }
    }

    public void Save()
    {
        lock (_gate)
        {
            var dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var items = _profiles.Values.OrderBy(p => p.FriendlyName, StringComparer.OrdinalIgnoreCase).ToList();
            var json = JsonSerializer.Serialize(items, JsonOptions);
            File.WriteAllText(_path, json);
        }
    }

    public DeviceProfile GetOrCreate(string endpointId, string? friendlyName = null)
    {
        lock (_gate)
        {
            if (!_profiles.TryGetValue(endpointId, out var profile))
            {
                profile = new DeviceProfile { EndpointId = endpointId, FriendlyName = friendlyName ?? string.Empty };
                _profiles[endpointId] = profile;
            }
            else if (!string.IsNullOrWhiteSpace(friendlyName))
            {
                profile.FriendlyName = friendlyName;
            }
            return Clone(profile);
        }
    }

    public IReadOnlyList<DeviceProfile> GetAll()
    {
        lock (_gate)
        {
            return _profiles.Values.Select(Clone).ToList();
        }
    }

    public void Upsert(DeviceProfile profile)
    {
        if (profile is null) throw new ArgumentNullException(nameof(profile));
        if (string.IsNullOrWhiteSpace(profile.EndpointId)) throw new ArgumentException("EndpointId is required.", nameof(profile));
        lock (_gate)
        {
            var normalized = Normalize(Clone(profile));
            normalized.UpdatedUtc = DateTimeOffset.UtcNow;
            _profiles[normalized.EndpointId] = normalized;
        }
    }

    public void SetLastSelectedRole(string endpointId, string role, string? friendlyName = null)
    {
        lock (_gate)
        {
            if (!_profiles.TryGetValue(endpointId, out var profile))
            {
                profile = new DeviceProfile { EndpointId = endpointId, FriendlyName = friendlyName ?? string.Empty };
                _profiles[endpointId] = profile;
            }
            profile.LastSelectedRole = role ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(friendlyName)) profile.FriendlyName = friendlyName;
            profile.UpdatedUtc = DateTimeOffset.UtcNow;
        }
    }

    public static DeviceProfile Normalize(DeviceProfile profile)
    {
        profile.Gain = Math.Clamp(profile.Gain, 0f, 1f);
        profile.SyncOffsetMs = Math.Clamp(profile.SyncOffsetMs, -500, 500);
        profile.EndpointId ??= string.Empty;
        profile.FriendlyName ??= string.Empty;
        profile.LastSelectedRole ??= string.Empty;
        return profile;
    }

    private static DeviceProfile Clone(DeviceProfile p) => new()
    {
        EndpointId = p.EndpointId,
        FriendlyName = p.FriendlyName,
        Gain = p.Gain,
        Muted = p.Muted,
        SyncOffsetMs = p.SyncOffsetMs,
        LastSelectedRole = p.LastSelectedRole,
        UpdatedUtc = p.UpdatedUtc,
    };
}
