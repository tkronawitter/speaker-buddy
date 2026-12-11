using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

[assembly: SupportedOSPlatform("windows")]

namespace SpeakerBuddy.App;

/// <summary>
/// The shell around <see cref="CommandLine"/> and <see cref="ConsoleModes"/>: console, serial port,
/// Ctrl+C and the tray message loop, the parts that need a real Windows session.
/// </summary>
internal static class Program
{
    private const int AttachParentProcess = -1;

    [STAThread]
    private static int Main(string[] args)
    {
        var command = CommandLine.Parse(args);

        // The program is a Windows (tray) application; console modes borrow the caller's console.
        if (command.ConsoleRequested && !Console.IsOutputRedirected)
        {
            AttachConsole(AttachParentProcess);
        }

        switch (command.Mode)
        {
            case Mode.Help:
                Console.WriteLine(CommandLine.Usage);
                return 0;
            case Mode.Invalid:
                if (!command.ConsoleRequested)
                {
                    // A tray start from a shortcut has no console to show the usage in: the log
                    // tells why nothing appeared in the notification area (#74)
                    new FileLog().Write(CommandLine.InvalidTrayStart(args));
                    AttachConsole(AttachParentProcess);
                }

                Console.Error.WriteLine(CommandLine.Usage);
                return 2;
            case Mode.Check:
                return ConsoleModes.Check(command.DeckPath!, command.Length, Console.Out, Console.Error);
            case Mode.Demo:
                return Demo(command.Port);
        }

        // Tray mode only: it owns the serial port and the daily log. --check and --help touch neither
        // and stay usable next to a running tray; --demo is a bench tool that Windows already keeps
        // off a port the tray holds (a COM port opens exclusively).
        var log = new FileLog();
        using var guard = SingleInstance.Acquire(SingleInstance.TrayName);
        if (guard.State == SingleInstanceState.AlreadyRunning)
        {
            log.Write("already running, exit");
            return 0;
        }

        if (guard.State == SingleInstanceState.GuardFailed)
        {
            log.Write($"single-instance guard failed, running without it: {guard.Error}");
        }

        LogUnhandledExceptions(log);
        log.DeleteOldFiles();
        ApplicationConfiguration.Initialize();
        using var runner = CreateRunner(command, log);
        // After the guard: only the one tray instance answers the installer's stop request (#52)
        using var stopRequest = StopSignal.Create(StopSignal.TrayName, log.Write);
        Application.Run(new TrayContext(runner, log, guard.Release, stopRequest));
        return 0;
    }

    /// <summary>The tray mode's runner as the command asks for it; the tests check the switches arrive.</summary>
    internal static TalkRunner CreateRunner(Command command, FileLog log) =>
        new(command.Length, command.Port, log, command.Rehearsal, autoStart: !command.NoAutoStart);

    // No dialog may ever cover the slides (A-03): an exception on the UI thread is logged and the
    // message loop goes on instead of WinForms showing its ThreadExceptionDialog. An exception on
    // another thread still ends the process, but leaves its reason in the log.
    private static void LogUnhandledExceptions(FileLog log)
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
            log.Write($"unhandled on the tray thread, ignored: {e.Exception.GetType().Name} {e.Exception.Message}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            log.Write($"unhandled, the program ends: {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            log.Write($"unobserved task exception, ignored: {e.Exception.GetType().Name} {e.Exception.Message}");
            e.SetObserved();
        };
    }

    private static int Demo(string? fixedPort)
    {
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            stop.Cancel();
        };

        using var link = new SerialLink(WindowsPortDiscovery.PortsFor(fixedPort), Console.Error.WriteLine);
        var clock = Stopwatch.StartNew();
        return ConsoleModes.Demo(link, Console.Out, stop.Token, () => clock.Elapsed,
            () => stop.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(1)));
    }

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);
}
