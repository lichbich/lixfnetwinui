using LixfnetWinUI.Services;
using Microsoft.UI.Xaml;

namespace LixfnetWinUI;

public partial class App : Application
{
    private Window? _mainWindow;

    public App()
    {
        InitializeComponent();
        // Start Rust Core + local cache load IMMEDIATELY in parallel with XAML init (0ms wasted!)
        _ = RustCoreBridge.BeginStartupPreload();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _ = RustCoreBridge.BeginStartupPreload();
        _mainWindow = new MainWindow();
        _mainWindow.Activate();
    }
}
