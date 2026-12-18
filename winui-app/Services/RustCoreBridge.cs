using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace LixfnetWinUI.Services;

/// <summary>
/// P/Invoke FFI Bridge to the compiled Rust Core (`lixfnet_core.dll`).
/// Uses Compile-Time Source-Generated JSON (`LixfnetJsonContext`) for 0ms reflection startup!
/// </summary>
public static class RustCoreBridge
{
    private const string DllName = "lixfnet_core.dll";

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void lixfnet_free_string(IntPtr ptr);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr lixfnet_init();

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr lixfnet_get_online_play_url(IntPtr m3u8Url);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr lixfnet_get_offline_play_url(IntPtr downloadId);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr lixfnet_get_cached_home_catalog();

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr lixfnet_get_home_catalog();

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr lixfnet_search_movies(IntPtr keyword, int page);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr lixfnet_browse_movies(IntPtr filterType, IntPtr slug, int page);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr lixfnet_get_movie_detail(IntPtr slug);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr lixfnet_start_download(IntPtr reqJson);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr lixfnet_pause_download(IntPtr downloadId);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr lixfnet_resume_download(IntPtr downloadId);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr lixfnet_delete_download(IntPtr downloadId);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr lixfnet_list_downloads();

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr lixfnet_save_watch_progress(IntPtr progressJson);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr lixfnet_list_watch_progress();

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr lixfnet_remove_watch_progress(IntPtr movieSlug);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr lixfnet_list_my_list();

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr lixfnet_toggle_my_list(IntPtr movieJson);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr lixfnet_auth_me_local();

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr lixfnet_auth_me();

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr lixfnet_auth_login(IntPtr username, IntPtr password);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr lixfnet_auth_logout();

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr lixfnet_auth_change_password(IntPtr oldPassword, IntPtr newPassword);

    private static IntPtr AllocUtf8(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value + "\0");
        var ptr = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, ptr, bytes.Length);
        return ptr;
    }

    private static string ReadAndFreeUtf8(IntPtr ptr)
    {
        if (ptr == IntPtr.Zero) return "{\"ok\":false,\"error\":\"Null pointer from Rust core\"}";
        try
        {
            return Marshal.PtrToStringUTF8(ptr) ?? "{\"ok\":false,\"error\":\"Invalid UTF8\"}";
        }
        finally
        {
            lixfnet_free_string(ptr);
        }
    }

    private static ApiEnvelope<T> Parse<T>(string json, JsonTypeInfo<ApiEnvelope<T>> typeInfo)
    {
        try
        {
            return JsonSerializer.Deserialize(json, typeInfo)
                ?? new ApiEnvelope<T> { Ok = false, Error = "Empty response" };
        }
        catch (Exception ex)
        {
            return new ApiEnvelope<T> { Ok = false, Error = ex.Message };
        }
    }

    public static InitInfo? LastInitInfo { get; private set; }

    public sealed class StartupPreloadBundle
    {
        public required ApiEnvelope<InitInfo> Init { get; init; }
        public ApiEnvelope<AuthUser?>? LocalAuth { get; init; }
        public ApiEnvelope<HomeCatalogResponse?>? CachedCatalog { get; init; }
        public ApiEnvelope<List<DownloadRecord>>? Downloads { get; init; }
        public ApiEnvelope<List<WatchProgressRecord>>? WatchProgress { get; init; }
        public ApiEnvelope<List<MovieCard>>? MyList { get; init; }
    }

    private static Task<StartupPreloadBundle>? _startupPreloadTask;

    /// <summary>
    /// Starts Rust Core + reads local auth, watch history, downloads, and cached Home catalog
    /// IMMEDIATELY in App.OnLaunched BEFORE MainWindow even paints Frame 1!
    /// </summary>
    public static Task<StartupPreloadBundle> BeginStartupPreload()
    {
        return _startupPreloadTask ??= Task.Run(() =>
        {
            var initJson = ReadAndFreeUtf8(lixfnet_init());
            var initRes = Parse(initJson, LixfnetJsonContext.Default.ApiEnvelopeInitInfo);
            if (initRes.Ok && initRes.Data != null) LastInitInfo = initRes.Data;
            if (!initRes.Ok)
            {
                return new StartupPreloadBundle { Init = initRes };
            }

            // All 5 calls are pure local RAM/disk reads (< 15ms total, zero network!)
            var authRes = Parse(ReadAndFreeUtf8(lixfnet_auth_me_local()), LixfnetJsonContext.Default.ApiEnvelopeAuthUser);
            var catRes = Parse(ReadAndFreeUtf8(lixfnet_get_cached_home_catalog()), LixfnetJsonContext.Default.ApiEnvelopeHomeCatalogResponse);
            var dlRes = Parse(ReadAndFreeUtf8(lixfnet_list_downloads()), LixfnetJsonContext.Default.ApiEnvelopeListDownloadRecord);
            var wpRes = Parse(ReadAndFreeUtf8(lixfnet_list_watch_progress()), LixfnetJsonContext.Default.ApiEnvelopeListWatchProgressRecord);
            var mlRes = Parse(ReadAndFreeUtf8(lixfnet_list_my_list()), LixfnetJsonContext.Default.ApiEnvelopeListMovieCard);

            return new StartupPreloadBundle
            {
                Init = initRes,
                LocalAuth = authRes,
                CachedCatalog = catRes,
                Downloads = dlRes,
                WatchProgress = wpRes,
                MyList = mlRes,
            };
        });
    }

    public static Task<ApiEnvelope<InitInfo>> InitAsync() => Task.Run(() =>
    {
        var json = ReadAndFreeUtf8(lixfnet_init());
        var res = Parse(json, LixfnetJsonContext.Default.ApiEnvelopeInitInfo);
        if (res.Ok && res.Data != null) LastInitInfo = res.Data;
        return res;
    });

    public static string GetOnlinePlayUrl(string m3u8Url)
    {
        var arg = AllocUtf8(m3u8Url);
        try
        {
            var res = Parse(ReadAndFreeUtf8(lixfnet_get_online_play_url(arg)), LixfnetJsonContext.Default.ApiEnvelopeString);
            return res.Ok && !string.IsNullOrEmpty(res.Data) ? res.Data : m3u8Url;
        }
        finally
        {
            Marshal.FreeHGlobal(arg);
        }
    }

    public static string GetOfflinePlayUrl(string downloadId)
    {
        var arg = AllocUtf8(downloadId);
        try
        {
            var res = Parse(ReadAndFreeUtf8(lixfnet_get_offline_play_url(arg)), LixfnetJsonContext.Default.ApiEnvelopeString);
            return res.Ok && !string.IsNullOrEmpty(res.Data) ? res.Data : "";
        }
        finally
        {
            Marshal.FreeHGlobal(arg);
        }
    }

    public static Task<ApiEnvelope<HomeCatalogResponse?>> GetCachedHomeCatalogAsync() => Task.Run(() =>
        Parse(ReadAndFreeUtf8(lixfnet_get_cached_home_catalog()), LixfnetJsonContext.Default.ApiEnvelopeHomeCatalogResponse));

    public static Task<ApiEnvelope<HomeCatalogResponse>> GetHomeCatalogAsync() => Task.Run(() =>
        Parse(ReadAndFreeUtf8(lixfnet_get_home_catalog()), LixfnetJsonContext.Default.ApiEnvelopeHomeCatalogResponse)!);

    public static Task<ApiEnvelope<List<MovieCard>>> SearchMoviesAsync(string keyword, int page = 1) => Task.Run(() =>
    {
        var arg = AllocUtf8(keyword);
        try
        {
            return Parse(ReadAndFreeUtf8(lixfnet_search_movies(arg, page)), LixfnetJsonContext.Default.ApiEnvelopeListMovieCard);
        }
        finally
        {
            Marshal.FreeHGlobal(arg);
        }
    });

    public static Task<ApiEnvelope<BrowsePageResponse>> BrowseMoviesAsync(string filterType, string slug, int page = 1) => Task.Run(() =>
    {
        var ftArg = AllocUtf8(filterType);
        var slArg = AllocUtf8(slug);
        try
        {
            return Parse(ReadAndFreeUtf8(lixfnet_browse_movies(ftArg, slArg, page)), LixfnetJsonContext.Default.ApiEnvelopeBrowsePageResponse);
        }
        finally
        {
            Marshal.FreeHGlobal(ftArg);
            Marshal.FreeHGlobal(slArg);
        }
    });

    public static Task<ApiEnvelope<MovieDetail>> GetMovieDetailAsync(string slug) => Task.Run(() =>
    {
        var arg = AllocUtf8(slug);
        try
        {
            return Parse(ReadAndFreeUtf8(lixfnet_get_movie_detail(arg)), LixfnetJsonContext.Default.ApiEnvelopeMovieDetail);
        }
        finally
        {
            Marshal.FreeHGlobal(arg);
        }
    });

    public static Task<ApiEnvelope<DownloadRecord>> StartDownloadAsync(StartDownloadRequest req) => Task.Run(() =>
    {
        var arg = AllocUtf8(JsonSerializer.Serialize(req, LixfnetJsonContext.Default.StartDownloadRequest));
        try
        {
            return Parse(ReadAndFreeUtf8(lixfnet_start_download(arg)), LixfnetJsonContext.Default.ApiEnvelopeDownloadRecord);
        }
        finally
        {
            Marshal.FreeHGlobal(arg);
        }
    });

    public static Task<ApiEnvelope<bool>> PauseDownloadAsync(string downloadId) => Task.Run(() =>
    {
        var arg = AllocUtf8(downloadId);
        try
        {
            return Parse(ReadAndFreeUtf8(lixfnet_pause_download(arg)), LixfnetJsonContext.Default.ApiEnvelopeBoolean);
        }
        finally
        {
            Marshal.FreeHGlobal(arg);
        }
    });

    public static Task<ApiEnvelope<DownloadRecord>> ResumeDownloadAsync(string downloadId) => Task.Run(() =>
    {
        var arg = AllocUtf8(downloadId);
        try
        {
            return Parse(ReadAndFreeUtf8(lixfnet_resume_download(arg)), LixfnetJsonContext.Default.ApiEnvelopeDownloadRecord);
        }
        finally
        {
            Marshal.FreeHGlobal(arg);
        }
    });

    public static Task<ApiEnvelope<bool>> DeleteDownloadAsync(string downloadId) => Task.Run(() =>
    {
        var arg = AllocUtf8(downloadId);
        try
        {
            return Parse(ReadAndFreeUtf8(lixfnet_delete_download(arg)), LixfnetJsonContext.Default.ApiEnvelopeBoolean);
        }
        finally
        {
            Marshal.FreeHGlobal(arg);
        }
    });

    public static Task<ApiEnvelope<List<DownloadRecord>>> ListDownloadsAsync() => Task.Run(() =>
        Parse(ReadAndFreeUtf8(lixfnet_list_downloads()), LixfnetJsonContext.Default.ApiEnvelopeListDownloadRecord));

    public static Task<ApiEnvelope<bool>> SaveWatchProgressAsync(WatchProgressRecord rec) => Task.Run(() =>
    {
        var arg = AllocUtf8(JsonSerializer.Serialize(rec, LixfnetJsonContext.Default.WatchProgressRecord));
        try
        {
            return Parse(ReadAndFreeUtf8(lixfnet_save_watch_progress(arg)), LixfnetJsonContext.Default.ApiEnvelopeBoolean);
        }
        finally
        {
            Marshal.FreeHGlobal(arg);
        }
    });

    public static Task<ApiEnvelope<List<WatchProgressRecord>>> ListWatchProgressAsync() => Task.Run(() =>
        Parse(ReadAndFreeUtf8(lixfnet_list_watch_progress()), LixfnetJsonContext.Default.ApiEnvelopeListWatchProgressRecord));

    public static Task<ApiEnvelope<bool>> RemoveWatchProgressAsync(string movieSlug) => Task.Run(() =>
    {
        var arg = AllocUtf8(movieSlug);
        try
        {
            return Parse(ReadAndFreeUtf8(lixfnet_remove_watch_progress(arg)), LixfnetJsonContext.Default.ApiEnvelopeBoolean);
        }
        finally
        {
            Marshal.FreeHGlobal(arg);
        }
    });

    public static Task<ApiEnvelope<List<MovieCard>>> ListMyListAsync() => Task.Run(() =>
        Parse(ReadAndFreeUtf8(lixfnet_list_my_list()), LixfnetJsonContext.Default.ApiEnvelopeListMovieCard));

    public static Task<ApiEnvelope<bool>> ToggleMyListAsync(MovieCard movie) => Task.Run(() =>
    {
        var arg = AllocUtf8(JsonSerializer.Serialize(movie, LixfnetJsonContext.Default.MovieCard));
        try
        {
            return Parse(ReadAndFreeUtf8(lixfnet_toggle_my_list(arg)), LixfnetJsonContext.Default.ApiEnvelopeBoolean);
        }
        finally
        {
            Marshal.FreeHGlobal(arg);
        }
    });

    public static Task<ApiEnvelope<AuthUser?>> AuthMeLocalAsync() => Task.Run(() =>
        Parse(ReadAndFreeUtf8(lixfnet_auth_me_local()), LixfnetJsonContext.Default.ApiEnvelopeAuthUser));

    public static Task<ApiEnvelope<AuthUser?>> AuthMeAsync() => Task.Run(() =>
        Parse(ReadAndFreeUtf8(lixfnet_auth_me()), LixfnetJsonContext.Default.ApiEnvelopeAuthUser));

    public static Task<ApiEnvelope<AuthUser>> AuthLoginAsync(string username, string password) => Task.Run(() =>
    {
        var uArg = AllocUtf8(username);
        var pArg = AllocUtf8(password);
        try
        {
            return Parse(ReadAndFreeUtf8(lixfnet_auth_login(uArg, pArg)), LixfnetJsonContext.Default.ApiEnvelopeAuthUser)!;
        }
        finally
        {
            Marshal.FreeHGlobal(uArg);
            Marshal.FreeHGlobal(pArg);
        }
    });

    public static Task<ApiEnvelope<bool>> AuthLogoutAsync() => Task.Run(() =>
        Parse(ReadAndFreeUtf8(lixfnet_auth_logout()), LixfnetJsonContext.Default.ApiEnvelopeBoolean));

    public static Task<ApiEnvelope<bool>> AuthChangePasswordAsync(string oldPassword, string newPassword) => Task.Run(() =>
    {
        var oArg = AllocUtf8(oldPassword);
        var nArg = AllocUtf8(newPassword);
        try
        {
            return Parse(ReadAndFreeUtf8(lixfnet_auth_change_password(oArg, nArg)), LixfnetJsonContext.Default.ApiEnvelopeBoolean);
        }
        finally
        {
            Marshal.FreeHGlobal(oArg);
            Marshal.FreeHGlobal(nArg);
        }
    });
}
