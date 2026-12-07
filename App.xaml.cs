// Copyright (c) 2026 AL JAME SAMIR. All rights reserved.
using System.Threading;
using System.Windows;

namespace Simple;

public partial class App : Application
{
    private const string MutexName = @"Local\SimpleGameLoopCompanion_SingleInstance";
    private const string ActivateEventName = @"Local\SimpleGameLoopCompanion_ActivateExisting";

    private Mutex? _instanceMutex;
    private EventWaitHandle? _activateEvent;

    protected override void OnStartup(StartupEventArgs e)
    {
        _instanceMutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        if (!createdNew)
        {
            try
            {
                using var existingEvent = EventWaitHandle.OpenExisting(ActivateEventName);
                existingEvent.Set();
            }
            catch { }

            Shutdown();
            return;
        }

        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
        var listener = new Thread(() =>
        {
            while (_activateEvent is not null)
            {
                try
                {
                    if (!_activateEvent.WaitOne()) break;
                    Dispatcher.Invoke(() =>
                    {
                        if (MainWindow is not { } win) return;
                        if (win.WindowState == WindowState.Minimized)
                            win.WindowState = WindowState.Normal;
                        win.Show();
                        win.Activate();
                        win.Topmost = true;
                        win.Topmost = false;
                        win.Focus();
                    });
                }
                catch
                {
                    break;
                }
            }
        })
        { IsBackground = true };
        listener.Start();

        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _activateEvent?.Dispose();
            _activateEvent = null;
            _instanceMutex?.ReleaseMutex();
            _instanceMutex?.Dispose();
        }
        catch { }

        base.OnExit(e);
    }
}
