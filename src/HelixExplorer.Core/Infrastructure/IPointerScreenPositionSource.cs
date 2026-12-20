namespace HelixExplorer.Core.Infrastructure;

public interface IPointerScreenPositionSource
{
    bool TryGetPosition(out (int X, int Y) position);
}
