using Windows.Media.Control;

namespace LiteGlass.Providers;

public readonly record struct MediaSnapshot(
    bool HasSession,
    bool IsPlaying,
    string Title,
    string Artist,
    string AppName,
    TimeSpan Position,
    TimeSpan Duration,
    DateTimeOffset LastUpdated);

/// <summary>
/// Event-driven Windows SMTC (GlobalSystemMediaTransportControls) listener.
/// Raises Changed only when session, playback state, metadata, or timeline updates.
/// </summary>
public sealed class MediaController : IDisposable
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _currentSession;
    private readonly object _gate = new();
    private bool _disposed;

    public MediaSnapshot Current { get; private set; } = new(
        HasSession: false,
        IsPlaying: false,
        Title: string.Empty,
        Artist: string.Empty,
        AppName: string.Empty,
        Position: TimeSpan.Zero,
        Duration: TimeSpan.Zero,
        LastUpdated: DateTimeOffset.UtcNow);

    public event Action? Changed;

    public MediaController()
    {
        _ = InitializeAsync();
    }

    private async Task InitializeAsync()
    {
        try
        {
            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            if (_disposed) return;

            lock (_gate)
            {
                _manager = manager;
                _manager.CurrentSessionChanged += OnCurrentSessionChanged;
            }

            AttachSession(manager.GetCurrentSession());
        }
        catch
        {
            // SMTC unavailable in restricted/headless sessions.
        }
    }

    private void OnCurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
    {
        if (_disposed) return;
        AttachSession(sender.GetCurrentSession());
    }

    private void AttachSession(GlobalSystemMediaTransportControlsSession? session)
    {
        lock (_gate)
        {
            if (_currentSession is not null)
            {
                _currentSession.MediaPropertiesChanged -= OnSessionChanged;
                _currentSession.PlaybackInfoChanged -= OnSessionChanged;
                _currentSession.TimelinePropertiesChanged -= OnSessionChanged;
            }

            _currentSession = session;

            if (_currentSession is not null)
            {
                _currentSession.MediaPropertiesChanged += OnSessionChanged;
                _currentSession.PlaybackInfoChanged += OnSessionChanged;
                _currentSession.TimelinePropertiesChanged += OnSessionChanged;
            }
        }

        _ = RefreshSnapshotAsync(session);
    }

    private void OnSessionChanged(GlobalSystemMediaTransportControlsSession sender, object args)
    {
        if (_disposed) return;
        _ = RefreshSnapshotAsync(sender);
    }

    private async Task RefreshSnapshotAsync(GlobalSystemMediaTransportControlsSession? session)
    {
        if (_disposed) return;

        if (session is null)
        {
            Current = new MediaSnapshot(
                false, false, string.Empty, string.Empty, string.Empty,
                TimeSpan.Zero, TimeSpan.Zero, DateTimeOffset.UtcNow);
            Changed?.Invoke();
            return;
        }

        try
        {
            var playback = session.GetPlaybackInfo();
            var timeline = session.GetTimelineProperties();
            var props = await session.TryGetMediaPropertiesAsync();
            if (_disposed) return;

            bool isPlaying = playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            string title = props?.Title ?? string.Empty;
            string artist = props?.Artist ?? string.Empty;
            string app = FormatSourceApp(session.SourceAppUserModelId);

            TimeSpan duration = timeline.EndTime > timeline.StartTime
                ? timeline.EndTime - timeline.StartTime
                : TimeSpan.Zero;
            TimeSpan position = timeline.Position >= timeline.StartTime
                ? timeline.Position - timeline.StartTime
                : timeline.Position;

            DateTimeOffset updated = timeline.LastUpdatedTime != default
                ? timeline.LastUpdatedTime
                : DateTimeOffset.UtcNow;

            Current = new MediaSnapshot(
                HasSession: !string.IsNullOrWhiteSpace(title) || isPlaying,
                IsPlaying: isPlaying,
                Title: title,
                Artist: artist,
                AppName: app,
                Position: position,
                Duration: duration,
                LastUpdated: updated);

            Changed?.Invoke();
        }
        catch
        {
            // Session may have closed mid-query.
        }
    }

    public TimeSpan GetInterpolatedPosition()
    {
        MediaSnapshot snap = Current;
        if (!snap.HasSession || snap.Duration <= TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        if (!snap.IsPlaying)
        {
            return snap.Position <= snap.Duration ? snap.Position : snap.Duration;
        }

        TimeSpan elapsed = DateTimeOffset.UtcNow - snap.LastUpdated;
        if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
        TimeSpan estimated = snap.Position + elapsed;
        return estimated <= snap.Duration ? estimated : snap.Duration;
    }

    public void TogglePlayPause()
    {
        GlobalSystemMediaTransportControlsSession? session;
        lock (_gate) session = _currentSession;
        if (session is not null)
        {
            _ = session.TryTogglePlayPauseAsync();
        }
    }

    public void Previous()
    {
        GlobalSystemMediaTransportControlsSession? session;
        lock (_gate) session = _currentSession;
        if (session is not null)
        {
            _ = session.TrySkipPreviousAsync();
        }
    }

    public void Next()
    {
        GlobalSystemMediaTransportControlsSession? session;
        lock (_gate) session = _currentSession;
        if (session is not null)
        {
            _ = session.TrySkipNextAsync();
        }
    }

    public void SeekRatio(double ratio)
    {
        GlobalSystemMediaTransportControlsSession? session;
        lock (_gate) session = _currentSession;
        MediaSnapshot snap = Current;
        if (session is null || snap.Duration <= TimeSpan.Zero)
        {
            return;
        }

        double clamped = Math.Clamp(ratio, 0.0, 1.0);
        long ticks = (long)(snap.Duration.Ticks * clamped);
        _ = session.TryChangePlaybackPositionAsync(ticks);
    }

    private static string FormatSourceApp(string? aumid)
    {
        if (string.IsNullOrWhiteSpace(aumid)) return "Media";
        int bang = aumid.IndexOf('!');
        string clean = bang > 0 ? aumid[..bang] : aumid;
        if (clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            clean = clean[..^4];
        }
        int dot = clean.LastIndexOf('.');
        return dot >= 0 && dot + 1 < clean.Length ? clean[(dot + 1)..] : clean;
    }

    public void Dispose()
    {
        _disposed = true;
        lock (_gate)
        {
            if (_currentSession is not null)
            {
                _currentSession.MediaPropertiesChanged -= OnSessionChanged;
                _currentSession.PlaybackInfoChanged -= OnSessionChanged;
                _currentSession.TimelinePropertiesChanged -= OnSessionChanged;
                _currentSession = null;
            }

            if (_manager is not null)
            {
                _manager.CurrentSessionChanged -= OnCurrentSessionChanged;
                _manager = null;
            }
        }
    }
}
