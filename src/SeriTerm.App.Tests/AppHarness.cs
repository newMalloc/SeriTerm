using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using SeriTerm.App.Common;
using SeriTerm.App.Services;
using SeriTerm.App.ViewModels;
using SeriTerm.Core.Framing;
using SeriTerm.Core.Serial;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace SeriTerm.App.Tests;

internal static class UiThread
{
    private static readonly Task<DispatcherQueue> Ready = Start();
    private static Window? _keepAliveWindow;

    private static Task<DispatcherQueue> Start()
    {
        var ready = new TaskCompletionSource<DispatcherQueue>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                RuntimeHelpers.RunModuleConstructor(typeof(App).Module.ModuleHandle);
                WinRT.ComWrappersSupport.InitializeComWrappers();
                Application.Start(initialization =>
                {
                    try
                    {
                        var queue = DispatcherQueue.GetForCurrentThread();
                        SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(queue));
                        _ = new App(launchWorkspace: false);
                        // Closing a test's window must leave the dispatcher available for the next test.
                        _keepAliveWindow = new Window();
                        ready.SetResult(queue);
                    }
                    catch (Exception ex) { ready.TrySetException(ex); }
                });
            }
            catch (Exception ex) { ready.TrySetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task;
    }

    public static async Task Run(Func<Task> test)
    {
        var dispatcher = await Ready.WaitAsync(TimeSpan.FromSeconds(20));
        await (await dispatcher.EnqueueAsync(test)).WaitAsync(TimeSpan.FromSeconds(30));
    }

    public static Task Drain() => DispatcherQueue.GetForCurrentThread()
        .EnqueueAsync(static () => { }, DispatcherQueuePriority.Low);
}

internal sealed class AppHarness : IAsyncDisposable
{
    public string DirectoryPath { get; } = Path.Combine(Path.GetTempPath(), "SeriTerm-tests-" + Guid.NewGuid().ToString("N"));
    public FakeTransport Transport { get; } = new();
    public FakeNotifier Notifier { get; } = new();
    public FakeDialogs Dialogs { get; } = new();
    public ThemeService Theme { get; } = new();
    public MainViewModel Vm { get; }

    public AppHarness(bool logging = false)
    {
        Directory.CreateDirectory(DirectoryPath);
        var settings = new AppSettings
        {
            McpEnabled = false, AutoReconnect = false, Framing = FramingMode.None,
            SaveRawLog = logging, LogDirectory = DirectoryPath,
        };
        Theme.Apply(ThemeMode.Dark);
        Vm = new MainViewModel(Transport, new PortFriendlyNameProvider(), Notifier,
            new MemorySettings(settings), Theme, Dialogs, NullLogger<MainViewModel>.Instance);
        if (logging) Vm.StartWorkspaceServices();
    }

    public async Task Connect()
    {
        await Transport.OpenAsync(new SerialSettings { PortName = "COM_TEST" });
        await UiThread.Drain();
    }

    public async ValueTask DisposeAsync()
    {
        await Vm.DisposeAsync();
        Directory.Delete(DirectoryPath, recursive: true);
    }
}

internal sealed class FakeTransport : ISerialTransport
{
    public TransportState State { get; private set; }
    public SerialSettings? CurrentSettings { get; private set; }
    public event EventHandler<TransportStateChangedEventArgs>? StateChanged;
    public event EventHandler<BytesReceivedEventArgs>? BytesReceived;
    public List<byte[]> Writes { get; } = [];
    public Func<CancellationToken, Task>? BeforeWrite { get; set; }
    public Func<SerialSettings, Exception?>? OpenFailure { get; set; }

    public void SetState(TransportState state)
    {
        var old = State;
        State = state;
        StateChanged?.Invoke(this, new TransportStateChangedEventArgs(old, state));
    }
    public Task OpenAsync(SerialSettings settings, CancellationToken cancellationToken = default)
    {
        if (OpenFailure?.Invoke(settings) is { } error) throw error;
        CurrentSettings = settings; SetState(TransportState.Open); return Task.CompletedTask;
    }
    public Task CloseAsync() { SetState(TransportState.Closed); return Task.CompletedTask; }
    public Task SetBaudRateAsync(int baudRate, CancellationToken cancellationToken = default)
    { CurrentSettings = CurrentSettings! with { BaudRate = baudRate }; return Task.CompletedTask; }
    public async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        if (BeforeWrite is not null) await BeforeWrite(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        lock (Writes) Writes.Add(data.ToArray());
    }
    public void Receive(byte[] bytes) => BytesReceived?.Invoke(this, new BytesReceivedEventArgs(bytes, Stopwatch.GetTimestamp()));
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class MemorySettings(AppSettings settings) : ISettingsStore
{
    public string FilePath => string.Empty;
    public AppSettings Load() => settings;
    public void Save(AppSettings value) { }
}

internal sealed class FakeNotifier : IUserNotifier
{
    public List<string> Errors { get; } = [];
    public void ShowError(string title, string message) => Errors.Add(title + ": " + message);
    public void ShowInfo(string title, string message) { }
    public Task<string?> AskTextAsync(string title, string prompt, string defaultValue) => Task.FromResult<string?>(null);
}

internal sealed class FakeDialogs : IFileDialogService
{
    public string? OpenPath { get; set; }
    public string? SavePath { get; set; }
    public Task<string?> AskOpenFileAsync(string filter, string title) => Task.FromResult(OpenPath);
    public Task<string?> AskSaveFileAsync(string defaultFileName, string filter, string title) => Task.FromResult(SavePath);
    public Task<string?> AskFolderAsync(string title, string? initialDirectory = null) => Task.FromResult<string?>(null);
}
