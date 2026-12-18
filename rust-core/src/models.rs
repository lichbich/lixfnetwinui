use serde::{Deserialize, Serialize};

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct MovieCard {
    pub id: String,
    pub slug: String,
    pub title: String,
    pub sub_title: String,
    pub movie_type: String, // "movie" | "series"
    pub year: i32,
    pub quality: String,
    pub lang: String,
    pub episode_current: String,
    pub poster_url: String,
    pub backdrop_url: String,
    pub logo_url: Option<String>,
    pub ribbon: Option<String>,
    pub tmdb_id: Option<String>,
    pub tmdb_type: Option<String>,
    pub rating: f64,
    pub genres: Vec<String>,
    #[serde(default)]
    pub country: String,
    #[serde(default)]
    pub country_slug: String,
    #[serde(default)]
    pub rank: Option<i32>,
    #[serde(default)]
    pub platform: Option<String>,
    #[serde(default)]
    pub platform_name: Option<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct EpisodeItem {
    pub name: String,
    pub slug: String,
    pub m3u8_url: String,
    pub embed_url: String,
    #[serde(default)]
    pub runtime_minutes: Option<i32>,
    #[serde(default)]
    pub still_url: Option<String>,
    #[serde(default)]
    pub episode_title: Option<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct EpisodeServer {
    pub server_name: String,
    pub items: Vec<EpisodeItem>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct MovieDetail {
    pub id: String,
    pub slug: String,
    pub title: String,
    pub sub_title: String,
    pub movie_type: String,
    pub year: i32,
    pub quality: String,
    pub lang: String,
    pub duration: String,
    pub episode_current: String,
    pub episode_total: String,
    pub description: String,
    pub poster_url: String,
    pub backdrop_url: String,
    pub logo_url: Option<String>,
    pub genres: Vec<String>,
    pub directors: Vec<String>,
    pub actors: Vec<String>,
    pub country: String,
    pub tmdb_id: Option<String>,
    pub tmdb_type: Option<String>,
    pub rating: f64,
    pub servers: Vec<EpisodeServer>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct HomeRowData {
    pub id: String,
    pub title: String,
    pub row_type: String, // "top10" | "standard"
    pub movies: Vec<MovieCard>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct HomeCatalogResponse {
    pub hero: Option<MovieCard>,
    #[serde(default)]
    pub hero_badge: String,
    #[serde(default)]
    pub rows: Vec<HomeRowData>,
    pub newly_updated: Vec<MovieCard>,
    pub series: Vec<MovieCard>,
    pub single_movies: Vec<MovieCard>,
    pub anime: Vec<MovieCard>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct DownloadRecord {
    pub id: String,
    pub movie_slug: String,
    pub movie_title: String,
    pub sub_title: String,
    pub episode_name: String,
    pub server_name: String,
    pub poster_local_path: String,
    pub poster_url: String,
    pub source_m3u8_url: String,
    pub local_m3u8_path: String,
    pub status: String, // "queued" | "downloading" | "paused" | "completed" | "failed"
    pub progress_percent: f64,
    pub completed_segments: i64,
    pub total_segments: i64,
    pub downloaded_bytes: i64,
    pub speed_bytes_per_sec: i64,
    pub error_message: Option<String>,
    pub created_at: i64,
    pub updated_at: i64,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct WatchProgressRecord {
    pub movie_slug: String,
    pub movie_title: String,
    pub sub_title: String,
    pub poster_url: String,
    pub backdrop_url: String,
    pub episode_name: String,
    pub server_name: String,
    pub m3u8_url: String,
    pub current_time_sec: f64,
    pub duration_sec: f64,
    pub progress_percent: f64,
    pub is_offline: bool,
    pub offline_download_id: Option<String>,
    pub updated_at: i64,
    #[serde(default)]
    pub cloud_key: Option<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct BrowsePageResponse {
    pub items: Vec<MovieCard>,
    pub page: i32,
    pub total_pages: i32,
    pub total_items: i32,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct StartDownloadRequest {
    pub movie_slug: String,
    pub movie_title: String,
    pub sub_title: String,
    pub episode_name: String,
    pub server_name: String,
    pub poster_url: String,
    pub m3u8_url: String,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct AuthUser {
    pub username: String,
    pub display_name: String,
    pub role: String, // "admin" | "member"
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ApiEnvelope<T: Serialize> {
    pub ok: bool,
    pub data: Option<T>,
    pub error: Option<String>,
}

impl<T: Serialize> ApiEnvelope<T> {
    pub fn success(data: T) -> String {
        serde_json::to_string(&ApiEnvelope {
            ok: true,
            data: Some(data),
            error: None,
        })
        .unwrap_or_else(|_| r#"{"ok":false,"error":"Serialization error"}"#.to_string())
    }

    pub fn fail(msg: impl Into<String>) -> String {
        serde_json::to_string(&ApiEnvelope::<()> {
            ok: false,
            data: None,
            error: Some(msg.into()),
        })
        .unwrap_or_else(|_| r#"{"ok":false,"error":"Unknown error"}"#.to_string())
    }
}
