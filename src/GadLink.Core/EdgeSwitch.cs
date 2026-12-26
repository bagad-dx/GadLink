namespace GadLink.Core;

public enum EdgePosition { Right, Left, Top, Bottom }

public enum SwitchAction { None, EnterRemote, ExitRemote }

/// <summary>
/// Pure state machine for crossing between the local screen and the remote one.
/// The local cursor enters remote mode after dwelling on the edge that faces the
/// remote PC (outside the corner dead zones). While remote, movement deltas move
/// a virtual cursor on the remote screen; crossing back over the entry edge
/// returns control locally. Other remote edges clamp.
/// Coordinates are pixels in each screen's virtual rectangle.
/// </summary>
public sealed class EdgeSwitch
{
    public int LocalWidth { get; set; }
    public int LocalHeight { get; set; }
    public int RemoteWidth { get; set; }
    public int RemoteHeight { get; set; }
    public EdgePosition Position { get; set; } = EdgePosition.Right;
    public int CornerDeadZone { get; set; } = 48;
    public int DwellMs { get; set; } = 150;
    /// <summary>How far past the entry edge the virtual cursor must push to return.</summary>
    public double ExitThreshold { get; set; } = 2;

    public bool IsRemote { get; private set; }
    public double VirtualX { get; private set; }
    public double VirtualY { get; private set; }

    private long? _edgeSinceMs;

    public EdgeSwitch(int localWidth, int localHeight, int remoteWidth, int remoteHeight)
    {
        LocalWidth = Math.Max(1, localWidth);
        LocalHeight = Math.Max(1, localHeight);
        RemoteWidth = Math.Max(1, remoteWidth);
        RemoteHeight = Math.Max(1, remoteHeight);
    }

    /// <summary>Feed local cursor positions while in local mode.</summary>
    public SwitchAction OnLocalMove(int x, int y, long nowMs)
    {
        if (IsRemote) return SwitchAction.None;

        if (!IsOnEntryEdge(x, y) || IsInCornerDeadZone(x, y))
        {
            _edgeSinceMs = null;
            return SwitchAction.None;
        }

        _edgeSinceMs ??= nowMs;
        if (nowMs - _edgeSinceMs.Value < DwellMs) return SwitchAction.None;

        EnterRemote(x, y);
        return SwitchAction.EnterRemote;
    }

    /// <summary>
    /// Feed movement deltas while in remote mode. Returns ExitRemote (with the
    /// local cursor position to restore) when the virtual cursor pushes back
    /// across the entry edge.
    /// </summary>
    public SwitchAction OnRemoteDelta(double dx, double dy, out int exitLocalX, out int exitLocalY)
    {
        exitLocalX = 0;
        exitLocalY = 0;
        if (!IsRemote) return SwitchAction.None;

        VirtualX += dx;
        VirtualY += dy;

        var crossedBack = Position switch
        {
            EdgePosition.Right => VirtualX < -ExitThreshold,
            EdgePosition.Left => VirtualX > RemoteWidth - 1 + ExitThreshold,
            EdgePosition.Bottom => VirtualY < -ExitThreshold,
            EdgePosition.Top => VirtualY > RemoteHeight - 1 + ExitThreshold,
            _ => false,
        };

        if (crossedBack)
        {
            (exitLocalX, exitLocalY) = ExitLocalPosition();
            IsRemote = false;
            _edgeSinceMs = null;
            return SwitchAction.ExitRemote;
        }

        // Clamp every edge except the entry edge: overshoot there must accumulate
        // across many small deltas, otherwise pushing back slowly never exits.
        switch (Position)
        {
            case EdgePosition.Right:
                VirtualX = Math.Min(VirtualX, RemoteWidth - 1);
                VirtualY = Math.Clamp(VirtualY, 0, RemoteHeight - 1);
                break;
            case EdgePosition.Left:
                VirtualX = Math.Max(VirtualX, 0);
                VirtualY = Math.Clamp(VirtualY, 0, RemoteHeight - 1);
                break;
            case EdgePosition.Bottom:
                VirtualY = Math.Min(VirtualY, RemoteHeight - 1);
                VirtualX = Math.Clamp(VirtualX, 0, RemoteWidth - 1);
                break;
            case EdgePosition.Top:
                VirtualY = Math.Max(VirtualY, 0);
                VirtualX = Math.Clamp(VirtualX, 0, RemoteWidth - 1);
                break;
        }
        return SwitchAction.None;
    }

    /// <summary>Enter remote mode programmatically (tombol Ambil Alih),
    /// landing in the middle of the remote screen.</summary>
    public void ForceEnterCenter()
    {
        IsRemote = true;
        _edgeSinceMs = null;
        VirtualX = RemoteWidth / 2.0;
        VirtualY = RemoteHeight / 2.0;
    }

    /// <summary>Force back to local mode (hotkey, disconnect, heartbeat loss).</summary>
    public (int X, int Y) ForceExit()
    {
        var pos = ExitLocalPosition();
        IsRemote = false;
        _edgeSinceMs = null;
        return pos;
    }

    public void Reset()
    {
        IsRemote = false;
        _edgeSinceMs = null;
    }

    private void EnterRemote(int localX, int localY)
    {
        IsRemote = true;
        _edgeSinceMs = null;
        switch (Position)
        {
            case EdgePosition.Right:
                VirtualX = 0;
                VirtualY = Scale(localY, LocalHeight, RemoteHeight);
                break;
            case EdgePosition.Left:
                VirtualX = RemoteWidth - 1;
                VirtualY = Scale(localY, LocalHeight, RemoteHeight);
                break;
            case EdgePosition.Bottom:
                VirtualY = 0;
                VirtualX = Scale(localX, LocalWidth, RemoteWidth);
                break;
            case EdgePosition.Top:
                VirtualY = RemoteHeight - 1;
                VirtualX = Scale(localX, LocalWidth, RemoteWidth);
                break;
        }
    }

    private (int X, int Y) ExitLocalPosition()
    {
        // Land a few pixels inside the local edge so we do not instantly re-enter.
        const int inset = 4;
        return Position switch
        {
            EdgePosition.Right => (LocalWidth - 1 - inset, (int)Math.Round(Scale(VirtualY, RemoteHeight, LocalHeight))),
            EdgePosition.Left => (inset, (int)Math.Round(Scale(VirtualY, RemoteHeight, LocalHeight))),
            EdgePosition.Bottom => ((int)Math.Round(Scale(VirtualX, RemoteWidth, LocalWidth)), LocalHeight - 1 - inset),
            EdgePosition.Top => ((int)Math.Round(Scale(VirtualX, RemoteWidth, LocalWidth)), inset),
            _ => (LocalWidth / 2, LocalHeight / 2),
        };
    }

    private bool IsOnEntryEdge(int x, int y) => Position switch
    {
        EdgePosition.Right => x >= LocalWidth - 1,
        EdgePosition.Left => x <= 0,
        EdgePosition.Bottom => y >= LocalHeight - 1,
        EdgePosition.Top => y <= 0,
        _ => false,
    };

    private bool IsInCornerDeadZone(int x, int y)
    {
        if (CornerDeadZone <= 0) return false;
        return Position switch
        {
            EdgePosition.Right or EdgePosition.Left =>
                y < CornerDeadZone || y > LocalHeight - 1 - CornerDeadZone,
            EdgePosition.Top or EdgePosition.Bottom =>
                x < CornerDeadZone || x > LocalWidth - 1 - CornerDeadZone,
            _ => false,
        };
    }

    private static double Scale(double value, int fromSize, int toSize)
    {
        if (fromSize <= 1 || toSize <= 1) return 0;
        return Math.Clamp(value / (fromSize - 1) * (toSize - 1), 0, toSize - 1);
    }
}
