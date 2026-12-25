// SharpHook's EventLoopGlobalHook, except that the native callback never throws (#528). Its Dispose closes the event
// queue before it stops the native hook, and its queue thread disposes the queue once drained; an input event in
// between (or after a failed stop) threw on the OS hook thread and ended Filee. Here the hook stops first, and an
// event that finds the queue closed is dropped: the hook is going away anyway. It can also keep a key press from the
// other apps (HoldBack), which has to be decided on the OS hook thread, before the event is queued.

using System.Collections.Concurrent;
using SharpHook;
using SharpHook.Data;
using SharpHook.Providers;

namespace Filee.App.Services.Triggers;

internal sealed class QueuedGlobalHook(IGlobalHookProvider? provider = null) : GlobalHookBase(provider)
{
    private readonly BlockingCollection<UioHookEvent> _events = [];
    private int _loopStarted;
    private KeyCode? _heldBack; // OS hook thread only

    /// <summary>
    /// Whether a key that just went down stays with Filee (Windows). Asked on the OS hook thread, which holds up all
    /// input until it answers: it must be quick. The key's repeats and its release then stay with Filee too.
    /// </summary>
    public Func<KeyCode, EventMask, bool>? HoldBack { get; set; }

    protected override void BeforeRun()
    {
        if (Interlocked.Exchange(ref _loopStarted, 1) == 0)
            new Thread(RunEventLoop) { IsBackground = true, Name = "Filee input events" }.Start();
    }

    // The OS hook thread: Windows holds the cursor until this returns, so it only queues.
    protected override void HandleHookEvent(ref UioHookEvent e)
    {
        if (e.Type == EventType.HookDisabled)
        {
            if (ShouldDispatchEvent(ref e))
                DispatchEvent(ref e);
            return;
        }
        // A press Filee never gets goes to the other apps; the release of one held back never does.
        if ((TryQueue(ref e) || e.Type == EventType.KeyReleased) && StaysWithFilee(e))
            e.Mask |= EventMask.SuppressEvent;
    }

    private bool TryQueue(ref UioHookEvent e)
    {
        if (!ShouldDispatchEvent(ref e))
            return false; // nobody listens to this kind of event
        try
        {
            return _events.TryAdd(e);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            return false; // closed: the hook is being disposed
        }
    }

    private bool StaysWithFilee(in UioHookEvent e)
    {
        if (e.Type is not (EventType.KeyPressed or EventType.KeyReleased))
            return false;
        var code = e.Keyboard.KeyCode;
        if (e.Type == EventType.KeyReleased)
        {
            if (_heldBack != code)
                return false;
            _heldBack = null;
            return true;
        }
        if (_heldBack == code)
            return true;
        try
        {
            if (HoldBack?.Invoke(code, e.Mask) != true)
                return false;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false; // nothing may be thrown into the native hook
        }
        _heldBack = code;
        return true;
    }

    protected override void Dispose(bool disposing)
    {
        try
        {
            base.Dispose(disposing); // stops the native hook first
        }
        finally
        {
            _events.CompleteAdding();
        }
    }

    private void RunEventLoop()
    {
        foreach (var queued in _events.GetConsumingEnumerable())
        {
            var e = queued;
            DispatchEvent(ref e);
        }
    }
}
