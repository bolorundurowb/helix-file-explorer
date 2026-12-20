using HelixExplorer.Core.Infrastructure;
using Vanara.PInvoke;
using static Vanara.PInvoke.User32;

namespace HelixExplorer.Windows.Shell;

public sealed class WinPointerScreenPositionSource : IPointerScreenPositionSource
{
    public bool TryGetPosition(out (int X, int Y) position)
    {
        try
        {
            if (GetCursorPos(out POINT point))
            {
                position = (point.X, point.Y);
                return true;
            }
        }
        catch
        {
        }

        position = default;
        return false;
    }
}
