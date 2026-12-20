using HelixExplorer.Core.Theming;

namespace HelixExplorer.MacOS;

internal sealed class MacTheme : ISystemThemeWatcher, IAccentColorSource, IHighContrastSource
{
    private readonly object _gate = new();
    private Timer? _timer;
    private (bool? Light, uint? Accent, bool Contrast) _last;
    private Action? _changed;

    public event Action? Changed
    {
        add
        {
            lock (_gate)
            {
                _changed += value;
                _timer ??= new Timer(Check, null, TimeSpan.Zero, TimeSpan.FromSeconds(2));
            }
        }
        remove
        {
            lock (_gate)
            {
                _changed -= value;
                if (_changed is null)
                {
                    _timer?.Dispose();
                    _timer = null;
                }
            }
        }
    }

    private static string? Preference(string key) => MacObjectiveC.WithPool(() =>
    {
        var defaults = MacObjectiveC.Send(MacObjectiveC.GetClass("NSUserDefaults"), "standardUserDefaults");
        var value = MacObjectiveC.Send(defaults, "objectForKey:", MacObjectiveC.String(key));
        return MacObjectiveC.ToString(MacObjectiveC.Send(value, "description"));
    });

    public bool? TryReadIsLightTheme() => !string.Equals(Preference("AppleInterfaceStyle"), "Dark", StringComparison.OrdinalIgnoreCase);

    public uint? TryReadAccentColor() => Preference("AppleAccentColor") switch
    {
        "-1" => 0xff8e8e93, "0" => 0xffff3b30, "1" => 0xffff9500, "2" => 0xffffcc00,
        "3" => 0xff34c759, "4" => 0xff007aff, "5" => 0xffaf52de, "6" => 0xffff2d55,
        _ => null
    };

    private bool IsHighContrast() => Preference("AppleIncreaseContrast") == "1";

    public HighContrastPalette? TryReadActivePalette()
    {
        if (!IsHighContrast()) return null;
        return TryReadIsLightTheme() == false
            ? new HighContrastPalette(0xff000000, 0xffffffff, 0xffffffff, 0xff000000, 0xffb0b0b0, 0xff70b7ff)
            : new HighContrastPalette(0xffffffff, 0xff000000, 0xff000000, 0xffffffff, 0xff555555, 0xff004a9e);
    }

    private void Check(object? _)
    {
        var state = (TryReadIsLightTheme(), TryReadAccentColor(), IsHighContrast());
        Action? changed;
        lock (_gate)
        {
            if (_timer is null || state == _last) return;
            _last = state;
            changed = _changed;
        }
        changed?.Invoke();
    }

    public void Dispose()
    {
        lock (_gate) { _timer?.Dispose(); _timer = null; _changed = null; }
    }
}
