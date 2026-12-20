using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using DualAudio.Windows.App.ViewModels;
using DualAudio.Windows.App.Services;

namespace DualAudio.Windows.App;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var store = new DeviceManager.DeviceProfileStore(DeviceManager.DeviceProfileStore.GetDefaultPath());
        store.Load();
        var deviceService = new DeviceEnumerationService();
        var engineService = new AudioEngineService();
        var syncPulseService = new SyncPulseService();
        var vm = new MainViewModel(deviceService, engineService, syncPulseService, store);

        _window = new MainWindow(vm);
        _window.Activate();
    }
}
