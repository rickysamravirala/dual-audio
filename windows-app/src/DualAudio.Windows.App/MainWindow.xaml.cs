using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using DualAudio.Windows.App.ViewModels;
using DualAudio.Windows.App.Services;
using System;

namespace DualAudio.Windows.App;

public sealed partial class MainWindow : Window
{
    private readonly TrayIconService _tray;
    private bool _exitRequested;

    public MainViewModel ViewModel { get; }

    public MainWindow(MainViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        ExtendsContentIntoTitleBar = false;

        _tray = new TrayIconService(this);
        _tray.OpenRequested += (_, _) => DispatcherQueue.TryEnqueue(ShowFromTray);
        _tray.ExitRequested += (_, _) => DispatcherQueue.TryEnqueue(ExitFromTray);
        _tray.Show();

        if (this.AppWindow is not null)
        {
            this.AppWindow.Closing += AppWindow_Closing;
        }
        this.Closed += MainWindow_Closed;
    }

    private void ShowFromTray()
    {
        this.AppWindow?.Show();
        this.Activate();
        ViewModel.IsMinimizedToTray = false;
        ViewModel.FooterHint = "Tip: delay the faster/wired endpoint (positive offset) so it lines up with Bluetooth.";
    }

    private void ExitFromTray()
    {
        _exitRequested = true;
        _tray.Hide();
        ViewModel.Dispose();
        Close();
    }

    private void AppWindow_Closing(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowClosingEventArgs args)
    {
        if (_exitRequested) return;
        // Minimize to tray / hide instead of closing.
        args.Cancel = true;
        this.AppWindow.Hide();
        ViewModel.IsMinimizedToTray = true;
        ViewModel.FooterHint = "DualAudio is still running in the background. Double-click tray icon to reopen, or right-click tray icon to exit.";
    }

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        _tray.Dispose();
        if (_exitRequested)
        {
            ViewModel.Dispose();
        }
    }
}
