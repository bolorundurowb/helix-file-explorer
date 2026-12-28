using HelixExplorer.Core.Localization;
using System.Runtime.InteropServices;
using HelixExplorer.Core.Infrastructure;
using Microsoft.Extensions.Logging;
using Vanara.PInvoke;
using static Vanara.PInvoke.Shell32;
using static Vanara.PInvoke.User32;
using Timer = System.Threading.Timer;

namespace HelixExplorer.Windows.Shell;

internal interface IWinTaskbarBackend : IDisposable
{
    bool TrySetProgressState(nint hwnd, TBPFLAG state);
    bool TrySetProgressValue(nint hwnd, ulong completed, ulong total);
    void Flash(nint hwnd);
    bool IsForeground(nint hwnd);
}

internal sealed class WinTaskbarBackend(ILogger logger) : IWinTaskbarBackend
{
    private ITaskbarList3? _taskbar;
    private bool _taskbarUnavailable;
    private bool _disposed;

    public bool TrySetProgressState(nint hwnd, TBPFLAG state)
    {
        if (!TryGetTaskbar(hwnd, out var taskbar))
            return false;

        try
        {
            taskbar.SetProgressState(hwnd, state);
            return true;
        }
        catch (COMException ex)
        {
            logger.LogDebug(ex, "SetProgressState({State}) failed", state);
            return false;
        }
    }

    public bool TrySetProgressValue(nint hwnd, ulong completed, ulong total)
    {
        if (!TryGetTaskbar(hwnd, out var taskbar))
            return false;

        try
        {
            taskbar.SetProgressValue(hwnd, completed, total);
            return true;
        }
        catch (COMException ex)
        {
            logger.LogDebug(ex, "SetProgressValue failed");
            return false;
        }
    }

    public void Flash(nint hwnd)
    {
        var info = new FLASHWINFO
        {
            cbSize = (uint)Marshal.SizeOf<FLASHWINFO>(),
            hwnd = hwnd,
            dwFlags = FLASHW.FLASHW_TRAY | FLASHW.FLASHW_TIMERNOFG,
            uCount = 0,
            dwTimeout = 0,
        };
        FlashWindowEx(in info);
    }

    /// <summary>
    /// True when this window or a dialog it owns is in front. The conflict dialog is an owned window,
    /// so comparing the foreground handle directly would treat the user answering it as away.
    /// </summary>
    public bool IsForeground(nint hwnd)
    {
        var foreground = GetForegroundWindow();
        if (foreground.IsNull)
            return false;

        var target = (HWND)hwnd;
        return foreground == target || GetAncestor(foreground, GetAncestorFlag.GA_ROOTOWNER) == target;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        if (_taskbar is not null)
        {
            Marshal.FinalReleaseComObject(_taskbar);
            _taskbar = null;
        }
    }

    private bool TryGetTaskbar(nint hwnd, out ITaskbarList3 taskbar)
    {
        taskbar = null!;
        if (hwnd == IntPtr.Zero || _taskbarUnavailable || _disposed)
            return false;

        if (_taskbar is null)
        {
            try
            {
                var created = (ITaskbarList3)new CTaskbarList();
                created.HrInit();
                _taskbar = created;
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException)
            {
                // Explorer replaced by a shell without a taskbar; stop retrying for this window.
                _taskbarUnavailable = true;
                logger.LogDebug(ex, "ITaskbarList3 unavailable");
                return false;
            }
        }

        taskbar = _taskbar;
        return true;
    }
}

/// <summary>
/// Taskbar progress (<c>ITaskbarList3</c>), paused and error states, taskbar flash, and a
/// notification-area balloon for one window.
/// </summary>
/// <remarks>
/// <c>ITaskbarList3</c> is apartment-threaded, so progress calls must come from the UI thread that
/// created it; the status centre raises them there. The balloon is used instead of a WinRT toast
/// because a toast needs a registered AppUserModelID and shortcut, which a portable run does not have;
/// Windows 10 and later render the balloon as a toast anyway.
/// </remarks>
public sealed class WinAttentionService : IAttentionService, IDisposable
{
    private const uint NotifyIconId = 1;
    private const ulong ProgressTotal = 100;

    // Long enough for the toast to be read; the icon is removed afterwards so the tray does not keep
    // a stray Helix entry after every operation.
    private static readonly TimeSpan NotifyIconLifetime = TimeSpan.FromSeconds(10);

    private readonly IUiHost _uiHost;
    private readonly ILogger<WinAttentionService> _logger;
    private readonly IWinTaskbarBackend _backend;
    private readonly object _notifyGate = new();
    private TBPFLAG _state = TBPFLAG.TBPF_NOPROGRESS;
    private int _percent = -1;
    private TBPFLAG _underlyingState = TBPFLAG.TBPF_NOPROGRESS;
    private int _underlyingPercent = -1;
    private int _interventionDepth;
    private string? _interventionReason;
    private HWND _notifyIconOwner;
    private Timer? _notifyIconTimer;
    private bool _disposed;

    public WinAttentionService(IUiHost uiHost, ILogger<WinAttentionService> logger)
        : this(uiHost, logger, new WinTaskbarBackend(logger))
    {
    }

    internal WinAttentionService(IUiHost uiHost, ILogger<WinAttentionService> logger, IWinTaskbarBackend backend)
    {
        _uiHost = uiHost;
        _logger = logger;
        _backend = backend;
    }

    public event EventHandler<string?>? InterventionChanged;

    public void ShowProgress(double? fraction)
    {
        if (_disposed)
            return;

        if (fraction is not { } value)
        {
            _underlyingState = TBPFLAG.TBPF_INDETERMINATE;
            _underlyingPercent = -1;
            if (_interventionDepth == 0)
                ApplyState(TBPFLAG.TBPF_INDETERMINATE);
            return;
        }

        // Report fires per item; the taskbar cannot show finer than a percent, so skip the COM call
        // for updates that would not change the bar.
        var percent = (int)(Math.Clamp(value, 0, 1) * ProgressTotal);
        _underlyingState = TBPFLAG.TBPF_NORMAL;
        _underlyingPercent = percent;

        if (_interventionDepth > 0)
            return;

        ApplyNormalValue(percent);
    }

    public void ShowPaused(double? fraction)
    {
        if (_disposed)
            return;

        var percent = fraction is { } value
            ? (int)(Math.Clamp(value, 0, 1) * ProgressTotal)
            : -1;
        _underlyingState = TBPFLAG.TBPF_PAUSED;
        _underlyingPercent = percent;

        if (_interventionDepth > 0)
            return;

        ApplyPausedValue(percent);
    }

    public void ShowError()
    {
        if (_disposed)
            return;

        _underlyingState = TBPFLAG.TBPF_ERROR;
        _underlyingPercent = -1;

        var hwnd = GetWindow();
        if (hwnd.IsNull)
            return;

        // An indeterminate or barely started operation has no visible bar, so fill it; otherwise
        // the error state would be invisible.
        if (_backend.TrySetProgressState((nint)hwnd, TBPFLAG.TBPF_ERROR))
        {
            _backend.TrySetProgressValue((nint)hwnd, ProgressTotal, ProgressTotal);
            _state = TBPFLAG.TBPF_ERROR;
            _percent = -1;
        }
    }

    public void ClearProgress()
    {
        _underlyingState = TBPFLAG.TBPF_NOPROGRESS;
        _underlyingPercent = -1;
        if (_interventionDepth > 0)
            return;

        ApplyState(TBPFLAG.TBPF_NOPROGRESS);
    }

    public IDisposable BeginIntervention(string? reason = null)
    {
        if (_disposed)
            return EmptyScope.Instance;

        _interventionDepth++;
        _interventionReason = string.IsNullOrWhiteSpace(reason) ? DomainStrings.Get("WaitingForYourDecision") : reason;

        if (_interventionDepth == 1)
        {
            var visiblePercent = _underlyingPercent > 0 ? _underlyingPercent : (int)ProgressTotal;
            ApplyPausedValue(visiblePercent);
            FlashIfInactive();
            InterventionChanged?.Invoke(this, _interventionReason);
        }

        return new InterventionScope(this);
    }

    private void EndIntervention()
    {
        if (_interventionDepth <= 0)
            return;

        _interventionDepth--;
        if (_interventionDepth > 0)
            return;

        _interventionReason = null;
        InterventionChanged?.Invoke(this, null);

        if (_disposed)
            return;

        switch (_underlyingState)
        {
            case TBPFLAG.TBPF_NORMAL when _underlyingPercent >= 0:
                ApplyNormalValue(_underlyingPercent);
                break;
            case TBPFLAG.TBPF_PAUSED:
                ApplyPausedValue(_underlyingPercent);
                break;
            case TBPFLAG.TBPF_ERROR:
                ShowError();
                break;
            default:
                ApplyState(_underlyingState);
                break;
        }
    }

    public void NotifyIfInactive(string title, string message, bool isError)
    {
        var hwnd = GetWindow();
        if (hwnd.IsNull || _backend.IsForeground((nint)hwnd))
            return;

        var data = new NOTIFYICONDATA
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
            hwnd = hwnd,
            uID = NotifyIconId,
            uFlags = NIF.NIF_TIP | NIF.NIF_INFO,
            szTip = title,
            szInfoTitle = title,
            szInfo = message,
            dwInfoFlags = (isError ? NIIF.NIIF_ERROR : NIIF.NIIF_INFO) | NIIF.NIIF_RESPECT_QUIET_TIME,
        };

        var icon = GetWindowIcon(hwnd);
        if (icon != IntPtr.Zero)
        {
            data.hIcon = icon;
            data.uFlags |= NIF.NIF_ICON;
        }

        lock (_notifyGate)
        {
            if (_disposed)
                return;

            try
            {
                var shown = !_notifyIconOwner.IsNull
                    ? Shell_NotifyIcon(NIM.NIM_MODIFY, in data)
                    : Shell_NotifyIcon(NIM.NIM_ADD, in data);
                if (!shown)
                    return;

                _notifyIconOwner = hwnd;
                _notifyIconTimer ??= new Timer(_ => RemoveNotifyIcon());
                _notifyIconTimer.Change(NotifyIconLifetime, Timeout.InfiniteTimeSpan);
            }
            catch (Exception ex) when (ex is COMException or EntryPointNotFoundException)
            {
                _logger.LogDebug(ex, "Shell_NotifyIcon failed");
            }
        }
    }

    public void FlashIfInactive()
    {
        var hwnd = GetWindow();
        if (hwnd.IsNull || _backend.IsForeground((nint)hwnd))
            return;

        _backend.Flash((nint)hwnd);
    }

    public void Dispose()
    {
        lock (_notifyGate)
        {
            if (_disposed)
                return;
            _disposed = true;
        }

        _interventionDepth = 0;
        _interventionReason = null;

        // Clear any lingering taskbar progress, paused or error indicator when the owning window closes.
        ApplyState(TBPFLAG.TBPF_NOPROGRESS);

        RemoveNotifyIcon();
        _notifyIconTimer?.Dispose();
        _backend.Dispose();
    }

    private void ApplyNormalValue(int percent)
    {
        if (_state == TBPFLAG.TBPF_NORMAL && percent == _percent)
            return;

        var hwnd = GetWindow();
        if (hwnd.IsNull)
            return;

        if (_state != TBPFLAG.TBPF_NORMAL)
            _backend.TrySetProgressState((nint)hwnd, TBPFLAG.TBPF_NORMAL);

        if (_backend.TrySetProgressValue((nint)hwnd, (ulong)percent, ProgressTotal))
        {
            _state = TBPFLAG.TBPF_NORMAL;
            _percent = percent;
        }
    }

    private void ApplyPausedValue(int percent)
    {
        // Fill the bar when progress is unknown or zero so the yellow paused indicator stays visible.
        var displayPercent = percent > 0 ? percent : (int)ProgressTotal;
        if (_state == TBPFLAG.TBPF_PAUSED && displayPercent == _percent)
            return;

        var hwnd = GetWindow();
        if (hwnd.IsNull)
            return;

        if (_backend.TrySetProgressState((nint)hwnd, TBPFLAG.TBPF_PAUSED))
        {
            _backend.TrySetProgressValue((nint)hwnd, (ulong)displayPercent, ProgressTotal);
            _state = TBPFLAG.TBPF_PAUSED;
            _percent = displayPercent;
        }
    }

    private void ApplyState(TBPFLAG state)
    {
        if (_state == state)
            return;

        var hwnd = GetWindow();
        if (hwnd.IsNull)
            return;

        if (_backend.TrySetProgressState((nint)hwnd, state))
        {
            _state = state;
            _percent = -1;
        }
    }

    private HWND GetWindow()
    {
        try
        {
            return _uiHost.GetMainWindowHandle();
        }
        catch (InvalidOperationException)
        {
            // Asked off the UI thread or after the window closed.
            return HWND.NULL;
        }
    }

    private static IntPtr GetWindowIcon(HWND hwnd)
    {
        var icon = SendMessage(hwnd, (uint)WindowMessage.WM_GETICON, (IntPtr)WM_ICON_WPARAM.ICON_SMALL2, IntPtr.Zero);
        if (icon == IntPtr.Zero)
            icon = SendMessage(hwnd, (uint)WindowMessage.WM_GETICON, (IntPtr)WM_ICON_WPARAM.ICON_BIG, IntPtr.Zero);
        return icon;
    }

    private void RemoveNotifyIcon()
    {
        lock (_notifyGate)
        {
            if (_notifyIconOwner.IsNull)
                return;

            var data = new NOTIFYICONDATA
            {
                cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
                hwnd = _notifyIconOwner,
                uID = NotifyIconId,
            };

            try
            {
                Shell_NotifyIcon(NIM.NIM_DELETE, in data);
            }
            catch (Exception ex) when (ex is COMException or EntryPointNotFoundException)
            {
                _logger.LogDebug(ex, "Shell_NotifyIcon delete failed");
            }

            _notifyIconOwner = HWND.NULL;
        }
    }

    private sealed class InterventionScope(WinAttentionService owner) : IDisposable
    {
        private int _ended;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _ended, 1) == 0)
                owner.EndIntervention();
        }
    }

    private sealed class EmptyScope : IDisposable
    {
        public static EmptyScope Instance { get; } = new();
        public void Dispose() { }
    }
}
