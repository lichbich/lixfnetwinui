mod downloader;
mod firebase_auth;
mod home_engine;
mod local_server;
mod m3u8_filter;
mod models;
mod phimapi;
mod storage;

use downloader::DownloadManager;
use models::{ApiEnvelope, MovieCard, StartDownloadRequest, WatchProgressRecord};
use once_cell::sync::OnceCell;
use reqwest::Client;
use std::ffi::{CStr, CString};
use std::os::raw::c_char;
use std::sync::Arc;
use storage::LocalDatabase;
use tokio::runtime::Runtime;

struct CoreState {
    rt: Runtime,
    client: Client,
    db: Arc<LocalDatabase>,
    downloader: Arc<DownloadManager>,
    local_port: u16,
}

static CORE: OnceCell<CoreState> = OnceCell::new();

fn to_c_string(s: String) -> *mut c_char {
    CString::new(s)
        .unwrap_or_else(|_| CString::new(r#"{"ok":false,"error":"CString null byte"}"#).unwrap())
        .into_raw()
}

unsafe fn from_c_str(ptr: *const c_char) -> String {
    if ptr.is_null() {
        return String::new();
    }
    CStr::from_ptr(ptr).to_string_lossy().into_owned()
}

fn ensure_core() -> Result<&'static CoreState, String> {
    CORE.get_or_try_init(|| {
        let rt = Runtime::new().map_err(|e| format!("Tokio runtime init failed: {}", e))?;
        let client = phimapi::build_http_client();
        let db = Arc::new(LocalDatabase::open()?);
        let downloader = Arc::new(DownloadManager::new(client.clone(), db.clone()));
        let local_port = rt.block_on(local_server::start_local_media_server(
            client.clone(),
            db.clone(),
        ))?;

        Ok(CoreState {
            rt,
            client,
            db,
            downloader,
            local_port,
        })
    })
}

/// Free a UTF-8 JSON string returned by any `lixfnet_*` FFI function.
#[no_mangle]
pub unsafe extern "C" fn lixfnet_free_string(ptr: *mut c_char) {
    if !ptr.is_null() {
        let _ = CString::from_raw(ptr);
    }
}

/// Initialize the Rust Core Engine, SQLite DB, and embedded local HTTP streaming server.
/// Returns JSON: `{ "ok": true, "data": { "localPort": 12345, "downloadsDir": "..." } }`
#[no_mangle]
pub extern "C" fn lixfnet_init() -> *mut c_char {
    match ensure_core() {
        Ok(core) => to_c_string(ApiEnvelope::success(serde_json::json!({
            "localPort": core.local_port,
            "dataDir": core.db.data_dir.to_string_lossy(),
            "downloadsDir": core.db.downloads_dir.to_string_lossy(),
        }))),
        Err(e) => to_c_string(ApiEnvelope::<()>::fail(e)),
    }
}

/// Build an ad-free local proxy URL for online HLS `.m3u8` playback.
#[no_mangle]
pub unsafe extern "C" fn lixfnet_get_online_play_url(m3u8_url: *const c_char) -> *mut c_char {
    let raw = from_c_str(m3u8_url);
    match ensure_core() {
        Ok(core) => {
            let url = format!(
                "http://127.0.0.1:{}/proxy/m3u8?url={}",
                core.local_port,
                urlencoding::encode(&raw)
            );
            to_c_string(ApiEnvelope::success(url))
        }
        Err(e) => to_c_string(ApiEnvelope::<()>::fail(e)),
    }
}

/// Build a 100% offline local HTTP URL for a downloaded movie/episode.
#[no_mangle]
pub unsafe extern "C" fn lixfnet_get_offline_play_url(download_id: *const c_char) -> *mut c_char {
    let id = from_c_str(download_id);
    match ensure_core() {
        Ok(core) => {
            let url = format!(
                "http://127.0.0.1:{}/offline/{}/index.m3u8",
                core.local_port,
                urlencoding::encode(&id)
            );
            to_c_string(ApiEnvelope::success(url))
        }
        Err(e) => to_c_string(ApiEnvelope::<()>::fail(e)),
    }
}

/// Fetch Instant Disk-Cached Home Catalog (< 2ms, zero network wait!) for instant Netflix-speed startup.
#[no_mangle]
pub extern "C" fn lixfnet_get_cached_home_catalog() -> *mut c_char {
    match ensure_core() {
        Ok(core) => to_c_string(ApiEnvelope::success(core.db.load_cached_home_catalog())),
        Err(e) => to_c_string(ApiEnvelope::<()>::fail(e)),
    }
}

/// Fetch Full Web-Parity Home catalog (All 6 rules: No China, Thai Horror only, Exact Badges, Top 10 Portrait Rows, Taste Recommendations).
#[no_mangle]
pub extern "C" fn lixfnet_get_home_catalog() -> *mut c_char {
    match ensure_core() {
        Ok(core) => {
            let watch_history = core.db.list_watch_progress().unwrap_or_default();
            let catalog = core
                .rt
                .block_on(home_engine::build_full_home_catalog(&core.client, &watch_history));
            core.db.save_cached_home_catalog(&catalog);
            to_c_string(ApiEnvelope::success(catalog))
        }
        Err(e) => to_c_string(ApiEnvelope::<()>::fail(e)),
    }
}

/// Search movies by keyword across PhimAPI.
#[no_mangle]
pub unsafe extern "C" fn lixfnet_search_movies(keyword: *const c_char, page: i32) -> *mut c_char {
    let kw = from_c_str(keyword);
    match ensure_core() {
        Ok(core) => {
            let items = core
                .rt
                .block_on(phimapi::search_movies(&core.client, &kw, page));
            to_c_string(ApiEnvelope::success(items))
        }
        Err(e) => to_c_string(ApiEnvelope::<()>::fail(e)),
    }
}

/// Paginated browse endpoint (`category` / `country` / `genre` / `latest`) matching web tabs!
#[no_mangle]
pub unsafe extern "C" fn lixfnet_browse_movies(
    filter_type: *const c_char,
    slug: *const c_char,
    page: i32,
) -> *mut c_char {
    let ft = from_c_str(filter_type);
    let sl = from_c_str(slug);
    match ensure_core() {
        Ok(core) => {
            let resp = core
                .rt
                .block_on(phimapi::browse_movies(&core.client, &ft, &sl, page));
            to_c_string(ApiEnvelope::success(resp))
        }
        Err(e) => to_c_string(ApiEnvelope::<()>::fail(e)),
    }
}

/// Fetch full movie detail + episodes + cross-verified TMDB backdrop/logo.
#[no_mangle]
pub unsafe extern "C" fn lixfnet_get_movie_detail(slug: *const c_char) -> *mut c_char {
    let s = from_c_str(slug);
    match ensure_core() {
        Ok(core) => match core.rt.block_on(phimapi::fetch_movie_detail(&core.client, &s)) {
            Ok(detail) => to_c_string(ApiEnvelope::success(detail)),
            Err(e) => to_c_string(ApiEnvelope::<()>::fail(e)),
        },
        Err(e) => to_c_string(ApiEnvelope::<()>::fail(e)),
    }
}

/// Start (or resume) downloading an HLS `.m3u8` movie/episode for offline playback.
#[no_mangle]
pub unsafe extern "C" fn lixfnet_start_download(req_json: *const c_char) -> *mut c_char {
    let raw = from_c_str(req_json);
    let parsed: Result<StartDownloadRequest, _> = serde_json::from_str(&raw);
    let req = match parsed {
        Ok(r) => r,
        Err(e) => return to_c_string(ApiEnvelope::<()>::fail(format!("Invalid request JSON: {}", e))),
    };

    match ensure_core() {
        Ok(core) => match core.downloader.start_or_resume(core.rt.handle(), req) {
            Ok(rec) => to_c_string(ApiEnvelope::success(rec)),
            Err(e) => to_c_string(ApiEnvelope::<()>::fail(e)),
        },
        Err(e) => to_c_string(ApiEnvelope::<()>::fail(e)),
    }
}

#[no_mangle]
pub unsafe extern "C" fn lixfnet_pause_download(download_id: *const c_char) -> *mut c_char {
    let id = from_c_str(download_id);
    match ensure_core() {
        Ok(core) => match core.downloader.pause_download(&id) {
            Ok(_) => to_c_string(ApiEnvelope::success(true)),
            Err(e) => to_c_string(ApiEnvelope::<()>::fail(e)),
        },
        Err(e) => to_c_string(ApiEnvelope::<()>::fail(e)),
    }
}

#[no_mangle]
pub unsafe extern "C" fn lixfnet_resume_download(download_id: *const c_char) -> *mut c_char {
    let id = from_c_str(download_id);
    match ensure_core() {
        Ok(core) => match core.downloader.resume_download(core.rt.handle(), &id) {
            Ok(rec) => to_c_string(ApiEnvelope::success(rec)),
            Err(e) => to_c_string(ApiEnvelope::<()>::fail(e)),
        },
        Err(e) => to_c_string(ApiEnvelope::<()>::fail(e)),
    }
}

#[no_mangle]
pub unsafe extern "C" fn lixfnet_delete_download(download_id: *const c_char) -> *mut c_char {
    let id = from_c_str(download_id);
    match ensure_core() {
        Ok(core) => match core.downloader.delete_download(&id) {
            Ok(_) => to_c_string(ApiEnvelope::success(true)),
            Err(e) => to_c_string(ApiEnvelope::<()>::fail(e)),
        },
        Err(e) => to_c_string(ApiEnvelope::<()>::fail(e)),
    }
}

#[no_mangle]
pub extern "C" fn lixfnet_list_downloads() -> *mut c_char {
    match ensure_core() {
        Ok(core) => match core.db.list_downloads() {
            Ok(list) => to_c_string(ApiEnvelope::success(list)),
            Err(e) => to_c_string(ApiEnvelope::<()>::fail(e)),
        },
        Err(e) => to_c_string(ApiEnvelope::<()>::fail(e)),
    }
}

#[no_mangle]
pub unsafe extern "C" fn lixfnet_save_watch_progress(progress_json: *const c_char) -> *mut c_char {
    let raw = from_c_str(progress_json);
    let rec: WatchProgressRecord = match serde_json::from_str(&raw) {
        Ok(r) => r,
        Err(e) => return to_c_string(ApiEnvelope::<()>::fail(format!("Invalid progress JSON: {}", e))),
    };
    match ensure_core() {
        Ok(core) => match core.db.upsert_watch_progress(&rec) {
            Ok(_) => {
                // If user is signed in, sync watch progress to Firebase RTDB in the background!
                if let Some(user) = core.db.get_auth_user() {
                    let client_c = core.client.clone();
                    let uname = user.username;
                    let rec_c = rec.clone();
                    core.rt.spawn(async move {
                        let _ = firebase_auth::push_watch_progress_to_cloud(&client_c, &uname, &rec_c).await;
                    });
                }
                to_c_string(ApiEnvelope::success(true))
            }
            Err(e) => to_c_string(ApiEnvelope::<()>::fail(e)),
        },
        Err(e) => to_c_string(ApiEnvelope::<()>::fail(e)),
    }
}

#[no_mangle]
pub extern "C" fn lixfnet_list_watch_progress() -> *mut c_char {
    match ensure_core() {
        Ok(core) => match core.db.list_watch_progress() {
            Ok(list) => to_c_string(ApiEnvelope::success(list)),
            Err(e) => to_c_string(ApiEnvelope::<()>::fail(e)),
        },
        Err(e) => to_c_string(ApiEnvelope::<()>::fail(e)),
    }
}

#[no_mangle]
pub unsafe extern "C" fn lixfnet_remove_watch_progress(movie_slug: *const c_char) -> *mut c_char {
    let slug = from_c_str(movie_slug);
    match ensure_core() {
        Ok(core) => match core.db.remove_watch_progress(&slug) {
            Ok(cloud_key) => {
                if let Some(user) = core.db.get_auth_user() {
                    let client_c = core.client.clone();
                    let uname = user.username;
                    let slug_c = slug.clone();
                    core.rt.spawn(async move {
                        let _ = firebase_auth::delete_watch_progress_from_cloud(
                            &client_c,
                            &uname,
                            &slug_c,
                            cloud_key.as_deref(),
                        )
                        .await;
                    });
                }
                to_c_string(ApiEnvelope::success(true))
            }
            Err(e) => to_c_string(ApiEnvelope::<()>::fail(e)),
        },
        Err(e) => to_c_string(ApiEnvelope::<()>::fail(e)),
    }
}

#[no_mangle]
pub extern "C" fn lixfnet_list_my_list() -> *mut c_char {
    match ensure_core() {
        Ok(core) => match core.db.list_my_list() {
            Ok(list) => to_c_string(ApiEnvelope::success(list)),
            Err(e) => to_c_string(ApiEnvelope::<()>::fail(e)),
        },
        Err(e) => to_c_string(ApiEnvelope::<()>::fail(e)),
    }
}

#[no_mangle]
pub unsafe extern "C" fn lixfnet_toggle_my_list(movie_json: *const c_char) -> *mut c_char {
    let raw = from_c_str(movie_json);
    let movie: MovieCard = match serde_json::from_str(&raw) {
        Ok(m) => m,
        Err(e) => return to_c_string(ApiEnvelope::<()>::fail(format!("Invalid movie JSON: {}", e))),
    };
    match ensure_core() {
        Ok(core) => match core.db.toggle_my_list(&movie) {
            Ok(added) => {
                if let Some(user) = core.db.get_auth_user() {
                    let client_c = core.client.clone();
                    let uname = user.username;
                    let movie_c = movie.clone();
                    core.rt.spawn(async move {
                        let _ = firebase_auth::sync_my_list_item_to_cloud(
                            &client_c,
                            &uname,
                            &movie_c,
                            added,
                        )
                        .await;
                    });
                }
                to_c_string(ApiEnvelope::success(added))
            }
            Err(e) => to_c_string(ApiEnvelope::<()>::fail(e)),
        },
        Err(e) => to_c_string(ApiEnvelope::<()>::fail(e)),
    }
}

/// Returns persisted local user session instantly (< 1ms, zero network blocking).
#[no_mangle]
pub extern "C" fn lixfnet_auth_me_local() -> *mut c_char {
    match ensure_core() {
        Ok(core) => to_c_string(ApiEnvelope::success(core.db.get_auth_user())),
        Err(e) => to_c_string(ApiEnvelope::<()>::fail(e)),
    }
}

/// Returns current persisted user session (if any) and refreshes cloud watchProgress when online.
#[no_mangle]
pub extern "C" fn lixfnet_auth_me() -> *mut c_char {
    match ensure_core() {
        Ok(core) => {
            let user = core.db.get_auth_user();
            if let Some(ref u) = user {
                let _ = core.rt.block_on(firebase_auth::sync_watch_progress_from_cloud(
                    &core.client,
                    &core.db,
                    &u.username,
                ));
            }
            to_c_string(ApiEnvelope::success(user))
        }
        Err(e) => to_c_string(ApiEnvelope::<()>::fail(e)),
    }
}

/// Authenticate user against Firebase Realtime Database (`lixfnet/users/{username}`) using bcrypt.
#[no_mangle]
pub unsafe extern "C" fn lixfnet_auth_login(
    username: *const c_char,
    password: *const c_char,
) -> *mut c_char {
    let u = from_c_str(username);
    let p = from_c_str(password);
    match ensure_core() {
        Ok(core) => match core
            .rt
            .block_on(firebase_auth::login(&core.client, &core.db, &u, &p))
        {
            Ok(user) => to_c_string(ApiEnvelope::success(user)),
            Err(e) => to_c_string(ApiEnvelope::<()>::fail(e)),
        },
        Err(e) => to_c_string(ApiEnvelope::<()>::fail(e)),
    }
}

/// Sign out current user session locally.
#[no_mangle]
pub extern "C" fn lixfnet_auth_logout() -> *mut c_char {
    match ensure_core() {
        Ok(core) => match core.db.set_auth_user(None) {
            Ok(_) => to_c_string(ApiEnvelope::success(true)),
            Err(e) => to_c_string(ApiEnvelope::<()>::fail(e)),
        },
        Err(e) => to_c_string(ApiEnvelope::<()>::fail(e)),
    }
}

/// Change current logged-in user's password in Firebase Realtime Database.
#[no_mangle]
pub unsafe extern "C" fn lixfnet_auth_change_password(
    old_password: *const c_char,
    new_password: *const c_char,
) -> *mut c_char {
    let old_p = from_c_str(old_password);
    let new_p = from_c_str(new_password);
    match ensure_core() {
        Ok(core) => match core
            .rt
            .block_on(firebase_auth::change_password(&core.client, &core.db, &old_p, &new_p))
        {
            Ok(_) => to_c_string(ApiEnvelope::success(true)),
            Err(e) => to_c_string(ApiEnvelope::<()>::fail(e)),
        },
        Err(e) => to_c_string(ApiEnvelope::<()>::fail(e)),
    }
}
