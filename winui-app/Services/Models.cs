using System.Text.Json.Serialization;

namespace LixfnetWinUI.Services;

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(ApiEnvelope<InitInfo>))]
[JsonSerializable(typeof(ApiEnvelope<string>))]
[JsonSerializable(typeof(ApiEnvelope<bool>))]
[JsonSerializable(typeof(ApiEnvelope<HomeCatalogResponse>))]
[JsonSerializable(typeof(ApiEnvelope<HomeCatalogResponse?>))]
[JsonSerializable(typeof(ApiEnvelope<List<MovieCard>>))]
[JsonSerializable(typeof(ApiEnvelope<BrowsePageResponse>))]
[JsonSerializable(typeof(ApiEnvelope<MovieDetail>))]
[JsonSerializable(typeof(ApiEnvelope<DownloadRecord>))]
[JsonSerializable(typeof(ApiEnvelope<List<DownloadRecord>>))]
[JsonSerializable(typeof(ApiEnvelope<List<WatchProgressRecord>>))]
[JsonSerializable(typeof(ApiEnvelope<AuthUser>))]
[JsonSerializable(typeof(ApiEnvelope<AuthUser?>))]
[JsonSerializable(typeof(StartDownloadRequest))]
[JsonSerializable(typeof(WatchProgressRecord))]
[JsonSerializable(typeof(MovieCard))]
internal sealed partial class LixfnetJsonContext : JsonSerializerContext
{
}

public sealed class PreviewHandoffState
{
    public string MovieSlug { get; init; } = "";
    public MovieDetail? Detail { get; init; }
    public string? PlaybackUrl { get; init; }
    public TimeSpan Position { get; init; }
    public bool IsMuted { get; init; } = true;
    public bool HasVideoPlaying { get; init; }
}

public sealed class AuthUser
{
    [JsonPropertyName("username")]
    public string Username { get; set; } = "";

    [JsonPropertyName("displayName")]
    public string DisplayName { get; set; } = "";

    [JsonPropertyName("role")]
    public string Role { get; set; } = "member";

    public string Initials
    {
        get
        {
            var src = !string.IsNullOrWhiteSpace(DisplayName) ? DisplayName.Trim() : Username.Trim();
            if (string.IsNullOrEmpty(src)) return "U";
            return src.Length >= 2 ? src[..2].ToUpperInvariant() : src.ToUpperInvariant();
        }
    }

    public string RoleLabel => Role == "admin" ? "Quản trị" : "Thành viên";
}

public sealed class ApiEnvelope<T>
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("data")]
    public T? Data { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }
}

public sealed class InitInfo
{
    [JsonPropertyName("localPort")]
    public int LocalPort { get; set; }

    [JsonPropertyName("dataDir")]
    public string DataDir { get; set; } = "";

    [JsonPropertyName("downloadsDir")]
    public string DownloadsDir { get; set; } = "";
}

public sealed class MovieCard
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("slug")]
    public string Slug { get; set; } = "";

    [JsonPropertyName("title")]
    public string Title { get; set; } = "";

    [JsonPropertyName("subTitle")]
    public string SubTitle { get; set; } = "";

    [JsonPropertyName("movieType")]
    public string MovieType { get; set; } = "movie";

    [JsonPropertyName("year")]
    public int Year { get; set; }

    [JsonPropertyName("quality")]
    public string Quality { get; set; } = "HD";

    [JsonPropertyName("lang")]
    public string Lang { get; set; } = "Vietsub";

    [JsonPropertyName("episodeCurrent")]
    public string EpisodeCurrent { get; set; } = "Full";

    [JsonPropertyName("posterUrl")]
    public string PosterUrl { get; set; } = "";

    [JsonPropertyName("backdropUrl")]
    public string BackdropUrl { get; set; } = "";

    [JsonPropertyName("logoUrl")]
    public string? LogoUrl { get; set; }

    [JsonPropertyName("ribbon")]
    public string? Ribbon { get; set; }

    [JsonPropertyName("tmdbId")]
    public string? TmdbId { get; set; }

    [JsonPropertyName("tmdbType")]
    public string? TmdbType { get; set; }

    [JsonPropertyName("rating")]
    public double Rating { get; set; }

    [JsonPropertyName("genres")]
    public List<string> Genres { get; set; } = new();

    [JsonPropertyName("country")]
    public string Country { get; set; } = "";

    [JsonPropertyName("countrySlug")]
    public string CountrySlug { get; set; } = "";

    [JsonPropertyName("rank")]
    public int? Rank { get; set; }

    [JsonPropertyName("platform")]
    public string? Platform { get; set; }

    [JsonPropertyName("platformName")]
    public string? PlatformName { get; set; }

    public string DisplayMeta => Year > 0 ? $"{Year} • {Quality} • {EpisodeCurrent}" : $"{Quality} • {EpisodeCurrent}";
    public string CompactMeta => Year > 0 ? $"{Year} • {Quality}" : Quality;
    public string TitleUpper => (Title ?? "").ToUpperInvariant();
    public string ImageUrl => !string.IsNullOrWhiteSpace(BackdropUrl) ? BackdropUrl : PosterUrl;
    public string PortraitImageUrl => !string.IsNullOrWhiteSpace(PosterUrl) ? PosterUrl : BackdropUrl;
    public bool HasRibbon => !string.IsNullOrWhiteSpace(Ribbon);
}

public sealed class EpisodeItem
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("slug")]
    public string Slug { get; set; } = "";

    [JsonPropertyName("m3u8Url")]
    public string M3u8Url { get; set; } = "";

    [JsonPropertyName("embedUrl")]
    public string EmbedUrl { get; set; } = "";

    [JsonPropertyName("runtimeMinutes")]
    public int? RuntimeMinutes { get; set; }

    [JsonPropertyName("stillUrl")]
    public string? StillUrl { get; set; }

    [JsonPropertyName("episodeTitle")]
    public string? EpisodeTitle { get; set; }

    public string DisplayName =>
        Name.StartsWith("Tập", StringComparison.OrdinalIgnoreCase) ||
        Name.Equals("Full", StringComparison.OrdinalIgnoreCase)
            ? Name
            : $"Tập {Name}";

    public string? FormattedDuration
    {
        get
        {
            if (RuntimeMinutes is not > 0) return null;
            int m = RuntimeMinutes.Value;
            return m >= 60 ? $"{m / 60}g {m % 60:D2}p" : $"{m} phút";
        }
    }
}

public sealed class EpisodeServer
{
    [JsonPropertyName("serverName")]
    public string ServerName { get; set; } = "Vietsub";

    [JsonPropertyName("items")]
    public List<EpisodeItem> Items { get; set; } = new();
}

public sealed class MovieDetail
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("slug")]
    public string Slug { get; set; } = "";

    [JsonPropertyName("title")]
    public string Title { get; set; } = "";

    [JsonPropertyName("subTitle")]
    public string SubTitle { get; set; } = "";

    [JsonPropertyName("movieType")]
    public string MovieType { get; set; } = "movie";

    [JsonPropertyName("year")]
    public int Year { get; set; }

    [JsonPropertyName("quality")]
    public string Quality { get; set; } = "HD";

    [JsonPropertyName("lang")]
    public string Lang { get; set; } = "Vietsub";

    [JsonPropertyName("duration")]
    public string Duration { get; set; } = "";

    [JsonPropertyName("episodeCurrent")]
    public string EpisodeCurrent { get; set; } = "";

    [JsonPropertyName("episodeTotal")]
    public string EpisodeTotal { get; set; } = "";

    [JsonPropertyName("description")]
    public string Description { get; set; } = "";

    [JsonPropertyName("posterUrl")]
    public string PosterUrl { get; set; } = "";

    [JsonPropertyName("backdropUrl")]
    public string BackdropUrl { get; set; } = "";

    [JsonPropertyName("logoUrl")]
    public string? LogoUrl { get; set; }

    [JsonPropertyName("genres")]
    public List<string> Genres { get; set; } = new();

    [JsonPropertyName("directors")]
    public List<string> Directors { get; set; } = new();

    [JsonPropertyName("actors")]
    public List<string> Actors { get; set; } = new();

    [JsonPropertyName("country")]
    public string Country { get; set; } = "";

    [JsonPropertyName("rating")]
    public double Rating { get; set; }

    [JsonPropertyName("servers")]
    public List<EpisodeServer> Servers { get; set; } = new();
}

public sealed class HomeRowData
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("title")]
    public string Title { get; set; } = "";

    [JsonPropertyName("rowType")]
    public string RowType { get; set; } = "standard";

    [JsonPropertyName("movies")]
    public List<MovieCard> Movies { get; set; } = new();
}

public sealed class BrowsePageResponse
{
    [JsonPropertyName("items")]
    public List<MovieCard> Items { get; set; } = new();

    [JsonPropertyName("page")]
    public int Page { get; set; } = 1;

    [JsonPropertyName("totalPages")]
    public int TotalPages { get; set; } = 1;

    [JsonPropertyName("totalItems")]
    public int TotalItems { get; set; }
}

public sealed class HomeCatalogResponse
{
    [JsonPropertyName("hero")]
    public MovieCard? Hero { get; set; }

    [JsonPropertyName("heroBadge")]
    public string HeroBadge { get; set; } = "";

    [JsonPropertyName("rows")]
    public List<HomeRowData> Rows { get; set; } = new();

    [JsonPropertyName("newlyUpdated")]
    public List<MovieCard> NewlyUpdated { get; set; } = new();

    [JsonPropertyName("series")]
    public List<MovieCard> Series { get; set; } = new();

    [JsonPropertyName("singleMovies")]
    public List<MovieCard> SingleMovies { get; set; } = new();

    [JsonPropertyName("anime")]
    public List<MovieCard> Anime { get; set; } = new();
}

public sealed class StartDownloadRequest
{
    [JsonPropertyName("movieSlug")]
    public string MovieSlug { get; set; } = "";

    [JsonPropertyName("movieTitle")]
    public string MovieTitle { get; set; } = "";

    [JsonPropertyName("subTitle")]
    public string SubTitle { get; set; } = "";

    [JsonPropertyName("episodeName")]
    public string EpisodeName { get; set; } = "";

    [JsonPropertyName("serverName")]
    public string ServerName { get; set; } = "";

    [JsonPropertyName("posterUrl")]
    public string PosterUrl { get; set; } = "";

    [JsonPropertyName("m3u8Url")]
    public string M3u8Url { get; set; } = "";
}

public sealed class DownloadRecord
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("movieSlug")]
    public string MovieSlug { get; set; } = "";

    [JsonPropertyName("movieTitle")]
    public string MovieTitle { get; set; } = "";

    [JsonPropertyName("subTitle")]
    public string SubTitle { get; set; } = "";

    [JsonPropertyName("episodeName")]
    public string EpisodeName { get; set; } = "";

    [JsonPropertyName("serverName")]
    public string ServerName { get; set; } = "";

    [JsonPropertyName("posterLocalPath")]
    public string PosterLocalPath { get; set; } = "";

    [JsonPropertyName("posterUrl")]
    public string PosterUrl { get; set; } = "";

    [JsonPropertyName("sourceM3u8Url")]
    public string SourceM3u8Url { get; set; } = "";

    [JsonPropertyName("localM3u8Path")]
    public string LocalM3u8Path { get; set; } = "";

    [JsonPropertyName("status")]
    public string Status { get; set; } = "queued";

    [JsonPropertyName("progressPercent")]
    public double ProgressPercent { get; set; }

    [JsonPropertyName("completedSegments")]
    public long CompletedSegments { get; set; }

    [JsonPropertyName("totalSegments")]
    public long TotalSegments { get; set; }

    [JsonPropertyName("downloadedBytes")]
    public long DownloadedBytes { get; set; }

    [JsonPropertyName("speedBytesPerSec")]
    public long SpeedBytesPerSec { get; set; }

    [JsonPropertyName("errorMessage")]
    public string? ErrorMessage { get; set; }

    [JsonPropertyName("createdAt")]
    public long CreatedAt { get; set; }

    [JsonPropertyName("updatedAt")]
    public long UpdatedAt { get; set; }

    public string SizeFormatted => FormatBytes(DownloadedBytes);

    public string SpeedFormatted =>
        Status == "downloading" && SpeedBytesPerSec > 0
            ? $"{FormatBytes(SpeedBytesPerSec)}/s"
            : "";

    public string StatusText => Status switch
    {
        "completed" => $"Sẵn sàng xem Offline • {SizeFormatted}",
        "downloading" => $"Đang tải {ProgressPercent:F0}% ({CompletedSegments}/{TotalSegments}) • {SizeFormatted}" + (SpeedBytesPerSec > 0 ? $" • {SpeedFormatted}" : ""),
        "paused" => $"Đã tạm dừng ({ProgressPercent:F0}%) • {SizeFormatted}",
        "failed" => ErrorMessage ?? "Tải lỗi — bấm Tiếp tục để thử lại",
        _ => "Đang chuẩn bị...",
    };

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024L * 1024L * 1024L) return $"{bytes / (1024.0 * 1024.0):F1} MB";
        return $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB";
    }
}

public sealed class WatchProgressRecord
{
    [JsonPropertyName("movieSlug")]
    public string MovieSlug { get; set; } = "";

    [JsonPropertyName("movieTitle")]
    public string MovieTitle { get; set; } = "";

    [JsonPropertyName("subTitle")]
    public string SubTitle { get; set; } = "";

    [JsonPropertyName("posterUrl")]
    public string PosterUrl { get; set; } = "";

    [JsonPropertyName("backdropUrl")]
    public string BackdropUrl { get; set; } = "";

    [JsonPropertyName("episodeName")]
    public string EpisodeName { get; set; } = "";

    [JsonPropertyName("serverName")]
    public string ServerName { get; set; } = "";

    [JsonPropertyName("m3u8Url")]
    public string M3u8Url { get; set; } = "";

    [JsonPropertyName("currentTimeSec")]
    public double CurrentTimeSec { get; set; }

    [JsonPropertyName("durationSec")]
    public double DurationSec { get; set; }

    [JsonPropertyName("progressPercent")]
    public double ProgressPercent { get; set; }

    [JsonPropertyName("isOffline")]
    public bool IsOffline { get; set; }

    [JsonPropertyName("offlineDownloadId")]
    public string? OfflineDownloadId { get; set; }

    [JsonPropertyName("updatedAt")]
    public long UpdatedAt { get; set; }
}
