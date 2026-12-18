using System.Text.Json;

namespace LixfnetWinUI.Services;

/// <summary>
/// Persisted global UI preferences stored atomically in `%LocalAppData%\LixfnetWinUI\ui_prefs.json`.
/// Synchronizes Trailer Audio Mute/Unmute identically across Hero Banner, Card Hover Popout, and Movie Detail Modal!
/// </summary>
public static class AppPreferences
{
    private sealed class PrefsData
    {
        public bool TrailerMuted { get; set; } = false; // Default ON (unmuted) on native desktop with smooth audio fade-in!
        public bool WindowMaximized { get; set; } = false;
        public int WindowWidth { get; set; } = 1380;
        public int WindowHeight { get; set; } = 860;
    }

    private static readonly string PrefsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LixfnetWinUI",
        "ui_prefs.json");

    private static readonly object SyncLock = new();
    private static bool _loaded;
    private static bool _isTrailerMuted;
    private static bool _windowMaximized;
    private static int _windowWidth = 1380;
    private static int _windowHeight = 860;

    public static event Action<bool>? TrailerMutedChanged;

    public static bool IsTrailerMuted
    {
        get
        {
            EnsureLoaded();
            return _isTrailerMuted;
        }
    }

    public static bool WindowMaximized
    {
        get { EnsureLoaded(); return _windowMaximized; }
    }

    public static int WindowWidth
    {
        get { EnsureLoaded(); return _windowWidth; }
    }

    public static int WindowHeight
    {
        get { EnsureLoaded(); return _windowHeight; }
    }

    public static string MuteIconGlyph => IsTrailerMuted ? "\uE74F" : "\uE767";

    private static void EnsureLoaded()
    {
        if (_loaded) return;
        lock (SyncLock)
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                if (File.Exists(PrefsPath))
                {
                    var raw = File.ReadAllText(PrefsPath);
                    var data = JsonSerializer.Deserialize<PrefsData>(raw);
                    if (data != null)
                    {
                        _isTrailerMuted = data.TrailerMuted;
                        _windowMaximized = data.WindowMaximized;
                        _windowWidth = Math.Clamp(data.WindowWidth, 960, 3840);
                        _windowHeight = Math.Clamp(data.WindowHeight, 640, 2160);
                        return;
                    }
                }
            }
            catch { }
            // Default to sound ON on native Windows desktop (saved automatically once user toggles!)
            _isTrailerMuted = false;
        }
    }

    public static bool ToggleTrailerMuted()
    {
        SetTrailerMuted(!IsTrailerMuted);
        return _isTrailerMuted;
    }

    public static void SetTrailerMuted(bool muted)
    {
        EnsureLoaded();
        bool changed;
        PrefsData snapshot;
        lock (SyncLock)
        {
            changed = _isTrailerMuted != muted;
            _isTrailerMuted = muted;
            snapshot = BuildSnapshotLocked();
        }

        if (changed)
        {
            SaveAsync(snapshot);
            TrailerMutedChanged?.Invoke(muted);
        }
    }

    public static void UpdateWindowState(bool maximized, int? normalWidth = null, int? normalHeight = null, bool sync = false)
    {
        EnsureLoaded();
        PrefsData snapshot;
        lock (SyncLock)
        {
            _windowMaximized = maximized;
            if (normalWidth is >= 960 and <= 3840) _windowWidth = normalWidth.Value;
            if (normalHeight is >= 640 and <= 2160) _windowHeight = normalHeight.Value;
            snapshot = BuildSnapshotLocked();
        }

        if (sync) SaveSync(snapshot);
        else SaveAsync(snapshot);
    }

    private static PrefsData BuildSnapshotLocked() => new()
    {
        TrailerMuted = _isTrailerMuted,
        WindowMaximized = _windowMaximized,
        WindowWidth = _windowWidth,
        WindowHeight = _windowHeight,
    };

    private static void SaveAsync(PrefsData data) => _ = Task.Run(() => SaveSync(data));

    private static void SaveSync(PrefsData data)
    {
        try
        {
            var dir = Path.GetDirectoryName(PrefsPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var json = JsonSerializer.Serialize(data);
            var tmp = PrefsPath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, PrefsPath, overwrite: true);
        }
        catch { }
    }
}
