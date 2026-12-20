using DualAudio.Windows.DeviceManager;
using Xunit;

namespace DualAudio.Windows.DeviceManager.Tests;

public class DeviceProfileStoreTests
{
    [Fact]
    public void SaveAndLoad_RoundTripsProfiles()
    {
        var dir = Path.Combine(Path.GetTempPath(), "DualAudioTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "profiles.json");
        try
        {
            var store = new DeviceProfileStore(path);
            store.Upsert(new DeviceProfile
            {
                EndpointId = "id-a",
                FriendlyName = "Speakers",
                Gain = 0.75f,
                Muted = true,
                SyncOffsetMs = 180,
                LastSelectedRole = "OutputA",
            });
            store.Upsert(new DeviceProfile
            {
                EndpointId = "id-b",
                FriendlyName = "Bluetooth Headset",
                Gain = 0.5f,
                Muted = false,
                SyncOffsetMs = -40,
                LastSelectedRole = "OutputB",
            });
            store.Save();

            var loaded = new DeviceProfileStore(path);
            loaded.Load();
            var all = loaded.GetAll().OrderBy(p => p.EndpointId).ToList();

            Assert.Equal(2, all.Count);
            Assert.Equal("id-a", all[0].EndpointId);
            Assert.Equal(0.75f, all[0].Gain, 3);
            Assert.True(all[0].Muted);
            Assert.Equal(180, all[0].SyncOffsetMs);
            Assert.Equal("OutputA", all[0].LastSelectedRole);
            Assert.Equal("id-b", all[1].EndpointId);
            Assert.Equal(-40, all[1].SyncOffsetMs);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Upsert_NormalizesOutOfRangeValues()
    {
        var store = new DeviceProfileStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json"));
        store.Upsert(new DeviceProfile
        {
            EndpointId = "id-x",
            FriendlyName = "Test",
            Gain = 2.5f,
            SyncOffsetMs = 5000,
        });

        var p = store.GetOrCreate("id-x");
        Assert.Equal(1.0f, p.Gain);
        Assert.Equal(500, p.SyncOffsetMs);

        store.Upsert(new DeviceProfile { EndpointId = "id-x", Gain = -1f, SyncOffsetMs = -999 });
        p = store.GetOrCreate("id-x");
        Assert.Equal(0f, p.Gain);
        Assert.Equal(-500, p.SyncOffsetMs);
    }
}
