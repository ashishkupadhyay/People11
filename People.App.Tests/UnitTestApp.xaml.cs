using Microsoft.UI.Xaml;
using Microsoft.VisualStudio.TestPlatform.TestExecutor;

// One window and one UI thread: the tests run one at a time (MSTEST0001).
[assembly: DoNotParallelize]

namespace People.AppTests;

/// <summary>
/// The test app: MSTest starts it, it opens one window, and tests marked [UITestMethod] run on that
/// window's UI thread (Microsoft Learn: "Test apps built with the Windows App SDK and WinUI 3").
/// </summary>
public partial class UnitTestApp : Application
{
    /// <summary>The one window, for tests that draw into it (RenderTargetBitmap of this window only).</summary>
    public static Window? TestWindow { get; private set; }

    public UnitTestApp() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        UnitTestClient.CreateDefaultUI();
        TestWindow = new Window { Title = "People app tests" };
        TestWindow.Activate();
        UITestMethodAttribute.DispatcherQueue = TestWindow.DispatcherQueue;
        UnitTestClient.Run(Environment.CommandLine);
    }
}