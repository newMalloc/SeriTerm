using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using SeriTerm.App.Services;
using SeriTerm.App.ViewModels;
using SeriTerm.Core.Serial;

namespace SeriTerm.App;

public partial class App : Application
{
    private ServiceProvider? _services;
    private IUserNotifier? _notifier;
    private readonly bool _launchWorkspace;

    internal MainWindow? MainWindow { get; private set; }

    internal static MainWindow? CurrentWindow => (Current as App)?.MainWindow;

    public App() : this(launchWorkspace: true) { }

    internal App(bool launchWorkspace)
    {
        _launchWorkspace = launchWorkspace;
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        if (!_launchWorkspace)
            return;

        UnhandledException += OnUiUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnAppDomainUnhandledException;

        try
        {
            var services = new ServiceCollection();
            services.AddLogging(builder => builder.AddDebug().SetMinimumLevel(LogLevel.Information));
            services.AddSingleton<ISettingsStore, JsonSettingsStore>();
            services.AddSingleton<IThemeService, ThemeService>();
            services.AddSingleton<IUserNotifier, MessageBoxNotifier>();
            services.AddSingleton<IFileDialogService, FileDialogService>();
            services.AddSingleton<PortFriendlyNameProvider>();
            services.AddSingleton<ISerialTransport, SerialPortTransport>();
            services.AddSingleton<MainViewModel>();
            services.AddSingleton<MainWindow>();
            _services = services.BuildServiceProvider();

            _notifier = _services.GetRequiredService<IUserNotifier>();

            var window = _services.GetRequiredService<MainWindow>();
            MainWindow = window;
            window.Activate();
        }
        catch (Exception ex)
        {
            WriteErrorLog(ex);
            MessageBoxNotifier.ShowNative(MainWindow, "SeriTerm", $"无法启动 SeriTerm：{ex.Message}", error: true);
            Environment.ExitCode = 1;
            Exit();
        }
    }

    internal void DisposeServices()
    {
        MainWindow = null;
        _notifier = null;
        AppDomain.CurrentDomain.UnhandledException -= OnAppDomainUnhandledException;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            if (_services is not null)
                _services.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            WriteErrorLog(ex);
        }
    }

    private void OnUiUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs args)
    {
        WriteErrorLog(args.Exception);
        args.Handled = true;
        try
        {
            _notifier?.ShowError("发生未处理的错误", $"{args.Exception.GetType().Name}: {args.Exception.Message}");
        }
        catch (Exception ex)
        {
            WriteErrorLog(ex);
        }
    }

    private static void OnAppDomainUnhandledException(object sender, System.UnhandledExceptionEventArgs args)
    {
        if (args.ExceptionObject is Exception exception)
        {
            WriteErrorLog(exception);
            MessageBoxNotifier.ShowNative(null, "SeriTerm 发生严重错误",
                $"{exception.GetType().Name}: {exception.Message}", error: true);
        }
    }

    internal static void WriteErrorLog(Exception exception)
    {
        try
        {
            var directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SeriTerm");
            Directory.CreateDirectory(directory);
            File.AppendAllText(Path.Combine(directory, "ui-errors.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {exception}{Environment.NewLine}{Environment.NewLine}",
                Encoding.UTF8);
        }
        catch (Exception)
        {
            // 记录诊断失败时保留原始异常。
        }
    }
}
