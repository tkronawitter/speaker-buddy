namespace SpeakerBuddy.App;

/// <summary>
/// Stop request from outside (#52): a named event per logon session that the installer and the
/// uninstaller set to stop a running tray program the same way as "Stop and release port", so the
/// port is released and the log gets its last lines. The tray instance creates it after it took the
/// single-instance guard and looks at it once a second.
/// </summary>
internal static class StopSignal
{
    /// <summary><c>Local\</c>, like <see cref="SingleInstance.TrayName"/>: only the own session can stop the tray.</summary>
    public const string TrayName = @"Local\SpeakerBuddy-Stop";

    /// <summary>
    /// Creates or opens the event, not set, or returns null and logs why. Never throws: without the
    /// event the tray still runs, and the installer falls back to ending the process.
    /// </summary>
    public static EventWaitHandle? Create(string name, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(log);
        try
        {
            var signal = new EventWaitHandle(false, EventResetMode.ManualReset, name, out var createdNew);
            if (!createdNew)
            {
                // Only a request made while this instance runs counts. The installer keeps its handle
                // open, so without this the tray it starts after the setup would stop itself at once
                try
                {
                    signal.Reset();
                }
                catch
                {
                    signal.Dispose();
                    throw;
                }
            }

            return signal;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
        {
            log($"stop signal not available, the installer cannot stop the program gently: {e.GetType().Name} {e.Message}");
            return null;
        }
    }
}
