using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using LegendaryExplorer.SharedUI.PeregrineTreeView;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests;

/// <summary>
/// Hosts the single STA thread and WPF <see cref="Application"/> shared by all WPF UI tests in this assembly.
/// WPF permits only one <see cref="Application"/> instance per process and binds it to the STA thread that created it,
/// so running tests on separate per-test or per-class STA threads causes cross-thread ownership failures.
/// </summary>
internal static class WpfTestDispatcher
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private static readonly Lazy<Dispatcher> StaDispatcher = new(() =>
    {
        var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                InitializeApplicationOnSta();
                ready.SetResult(Dispatcher.CurrentDispatcher);
            }
            catch (Exception ex)
            {
                ready.SetException(ex);
                return;
            }

            Dispatcher.Run();
        })
        {
            IsBackground = true,
            Name = nameof(WpfTestDispatcher)
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task.GetAwaiter().GetResult();
    });

    public static Dispatcher Dispatcher => StaDispatcher.Value;

    public static void Run(Action action)
    {
        Dispatcher dispatcher = StaDispatcher.Value;
        if (dispatcher.CheckAccess())
        {
            action();
            return;
        }

        Gate.Wait();
        try
        {
            dispatcher.Invoke(action);
        }
        finally
        {
            Gate.Release();
        }
    }

    public static async Task<T> RunAsync<T>(Func<Task<T>> action)
    {
        Dispatcher dispatcher = StaDispatcher.Value;
        if (dispatcher.CheckAccess())
        {
            return await action().ConfigureAwait(false);
        }

        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await dispatcher.InvokeAsync(action).Task.Unwrap().ConfigureAwait(false);
        }
        finally
        {
            Gate.Release();
        }
    }

    private static void InitializeApplicationOnSta()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(App).Assembly);
        Application app = Application.Current ?? new Application();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Resources = (ResourceDictionary)Application.LoadComponent(
            new Uri("/LegendaryExplorer;component/AppResources.xaml", UriKind.Relative));
        DispatcherHelper.Initialize();
    }
}

/// <summary>
/// Shadows MSTest's per-test-thread <c>STATestMethodAttribute</c> for all tests in <see cref="LegendaryExplorer.Tests"/>
/// so every <c>[STATestMethod]</c> executes on the single shared <see cref="WpfTestDispatcher"/> STA thread that owns
/// <see cref="Application.Current"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class STATestMethodAttribute : TestMethodAttribute
{
    public STATestMethodAttribute(
        [CallerFilePath] string callerFilePath = "",
        [CallerLineNumber] int callerLineNumber = -1)
        : base(callerFilePath, callerLineNumber)
    {
    }

    public override Task<TestResult[]> ExecuteAsync(ITestMethod testMethod) =>
        WpfTestDispatcher.RunAsync(() => base.ExecuteAsync(testMethod));
}
