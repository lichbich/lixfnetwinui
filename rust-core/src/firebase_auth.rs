use crate::models::{AuthUser, MovieCard, WatchProgressRecord};
use crate::storage::LocalDatabase;
use base64::engine::general_purpose::URL_SAFE_NO_PAD;
use base64::Engine;
use reqwest::Client;
use rsa::pkcs1v15::SigningKey;
use rsa::pkcs8::DecodePrivateKey;
use rsa::signature::{SignatureEncoding, Signer};
use rsa::RsaPrivateKey;
use serde_json::{json, Value};
use sha2::Sha256;
use std::collections::HashMap;
use std::path::{Path, PathBuf};
use std::sync::{Mutex, OnceLock};
use std::time::{Instant, SystemTime, UNIX_EPOCH};

#[derive(Clone)]
struct FirebaseConfig {
    client_email: String,
    private_key_pem: String,
    database_url: String,
}

struct CachedToken {
    access_token: String,
    fetched_at: Instant,
}

fn token_cache() -> &'static Mutex<Option<CachedToken>> {
    static CELL: OnceLock<Mutex<Option<CachedToken>>> = OnceLock::new();
    CELL.get_or_init(|| Mutex::new(None))
}

fn now_unix_secs() -> u64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_secs())
        .unwrap_or(0)
}

fn parse_dotenv_file(path: &Path) -> HashMap<String, String> {
    let mut map = HashMap::new();
    let Ok(content) = std::fs::read_to_string(path) else {
        return map;
    };
    for raw_line in content.lines() {
        let line = raw_line.trim();
        if line.is_empty() || line.starts_with('#') {
            continue;
        }
        if let Some((k, v)) = line.split_once('=') {
            let key = k.trim().to_string();
            let mut val = v.trim().to_string();
            if (val.starts_with('"') && val.ends_with('"') && val.len() >= 2)
                || (val.starts_with('\'') && val.ends_with('\'') && val.len() >= 2)
            {
                val = val[1..val.len() - 1].to_string();
            }
            map.insert(key, val);
        }
    }
    map
}

fn find_dotenv_map() -> HashMap<String, String> {
    let mut candidates: Vec<PathBuf> = Vec::new();
    if let Ok(exe) = std::env::current_exe() {
        let mut dir_opt = exe.parent();
        for _ in 0..6 {
            if let Some(dir) = dir_opt {
                candidates.push(dir.join(".env"));
                dir_opt = dir.parent();
            } else {
                break;
            }
        }
    }
    // Installed app persistent data folder (`%LocalAppData%\LixfnetWinUI\.env`)
    if let Some(local_app_data) = dirs::data_local_dir() {
        candidates.push(local_app_data.join("LixfnetWinUI").join(".env"));
    }
    if let Ok(cwd) = std::env::current_dir() {
        candidates.push(cwd.join(".env"));
        if let Some(p) = cwd.parent() {
            candidates.push(p.join(".env"));
        }
    }

    for path in candidates {
        if path.exists() {
            let parsed = parse_dotenv_file(&path);
            if parsed.contains_key("FIREBASE_PRIVATE_KEY") && parsed.contains_key("FIREBASE_CLIENT_EMAIL") {
                return parsed;
            }
        }
    }
    HashMap::new()
}

fn load_firebase_config() -> Result<FirebaseConfig, String> {
    let file_env = find_dotenv_map();
    let get_var = |name: &str| -> Option<String> {
        std::env::var(name)
            .ok()
            .filter(|s| !s.trim().is_empty())
            .or_else(|| file_env.get(name).cloned().filter(|s| !s.trim().is_empty()))
    };

    let client_email = get_var("FIREBASE_CLIENT_EMAIL")
        .ok_or_else(|| "Thiếu cấu hình FIREBASE_CLIENT_EMAIL trong file .env".to_string())?;
    let raw_key = get_var("FIREBASE_PRIVATE_KEY")
        .ok_or_else(|| "Thiếu cấu hình FIREBASE_PRIVATE_KEY trong file .env".to_string())?;
    let private_key_pem = raw_key.replace("\\n", "\n");

    let project_id = get_var("FIREBASE_PROJECT_ID").unwrap_or_default();
    let database_url = get_var("FIREBASE_DATABASE_URL")
        .or_else(|| {
            if !project_id.is_empty() {
                Some(format!("https://{}-default-rtdb.firebaseio.com", project_id))
            } else {
                None
            }
        })
        .ok_or_else(|| "Thiếu cấu hình FIREBASE_DATABASE_URL trong file .env".to_string())?
        .trim_end_matches('/')
        .to_string();

    Ok(FirebaseConfig {
        client_email,
        private_key_pem,
        database_url,
    })
}

async fn get_access_token(client: &Client, cfg: &FirebaseConfig) -> Result<String, String> {
    if let Ok(guard) = token_cache().lock() {
        if let Some(ref c) = *guard {
            if c.fetched_at.elapsed().as_secs() < 3000 {
                return Ok(c.access_token.clone());
            }
        }
    }

    let now = now_unix_secs();
    let header = URL_SAFE_NO_PAD.encode(br#"{"alg":"RS256","typ":"JWT"}"#);
    let claims_json = json!({
        "iss": cfg.client_email,
        "scope": "https://www.googleapis.com/auth/firebase.database https://www.googleapis.com/auth/userinfo.email",
        "aud": "https://oauth2.googleapis.com/token",
        "iat": now,
        "exp": now + 3600
    })
    .to_string();
    let claims = URL_SAFE_NO_PAD.encode(claims_json.as_bytes());
    let signing_input = format!("{}.{}", header, claims);

    let private_key = RsaPrivateKey::from_pkcs8_pem(&cfg.private_key_pem)
        .map_err(|e| format!("Private key Firebase không hợp lệ: {}", e))?;
    let signing_key = SigningKey::<Sha256>::new(private_key);
    let signature = signing_key.sign(signing_input.as_bytes());
    let sig_b64 = URL_SAFE_NO_PAD.encode(signature.to_bytes());
    let assertion = format!("{}.{}", signing_input, sig_b64);

    let resp = client
        .post("https://oauth2.googleapis.com/token")
        .form(&[
            ("grant_type", "urn:ietf:params:oauth:grant-type:jwt-bearer"),
            ("assertion", assertion.as_str()),
        ])
        .send()
        .await
        .map_err(|e| format!("Không thể kết nối máy chủ xác thực Google: {}", e))?;

    if !resp.status().is_success() {
        let status = resp.status();
        let body = resp.text().await.unwrap_or_default();
        return Err(format!("Xác thực Firebase thất bại (HTTP {}): {}", status, body));
    }

    let json: Value = resp
        .json()
        .await
        .map_err(|e| format!("Lỗi đọc token OAuth2: {}", e))?;
    let token = json
        .get("access_token")
        .and_then(|x| x.as_str())
        .ok_or_else(|| "Google OAuth2 không trả về access_token".to_string())?
        .to_string();

    if let Ok(mut guard) = token_cache().lock() {
        *guard = Some(CachedToken {
            access_token: token.clone(),
            fetched_at: Instant::now(),
        });
    }

    Ok(token)
}

fn sanitize_firebase_key(key: &str) -> String {
    key.chars()
        .map(|c| match c {
            '/' | '.' | '#' | '$' | '[' | ']' => '_',
            other => other,
        })
        .collect()
}

pub async fn login(
    client: &Client,
    db: &LocalDatabase,
    username: &str,
    password: &str,
) -> Result<AuthUser, String> {
    let clean_username = username.trim().to_lowercase();
    if clean_username.is_empty() || password.is_empty() {
        return Err("Vui lòng nhập đầy đủ tên đăng nhập và mật khẩu.".to_string());
    }

    let cfg = load_firebase_config()?;
    let token = get_access_token(client, &cfg).await?;

    let user_url = format!(
        "{}/lixfnet/users/{}.json?access_token={}",
        cfg.database_url,
        urlencoding::encode(&clean_username),
        urlencoding::encode(&token)
    );

    let resp = client
        .get(&user_url)
        .send()
        .await
        .map_err(|e| format!("Lỗi kết nối Firebase: {}", e))?;
    if !resp.status().is_success() {
        return Err(format!("Firebase trả về HTTP {}", resp.status()));
    }

    let val: Value = resp
        .json()
        .await
        .map_err(|e| format!("Lỗi phân tích dữ liệu tài khoản: {}", e))?;

    if val.is_null() || !val.is_object() {
        return Err("Tài khoản không tồn tại. Vui lòng kiểm tra lại tên đăng nhập.".to_string());
    }

    let stored_hash = val
        .get("passwordHash")
        .and_then(|x| x.as_str())
        .unwrap_or("");
    if stored_hash.is_empty() {
        return Err("Tài khoản chưa có mật khẩu hợp lệ trên hệ thống.".to_string());
    }

    let bcrypt_ok = bcrypt::verify(password, stored_hash).unwrap_or(false);
    if !bcrypt_ok {
        if stored_hash == password {
            // Legacy plaintext auto-upgrade to bcrypt cost 10 (exact match to web login/route.ts)
            if let Ok(new_hash) = bcrypt::hash(password, 10) {
                let _ = client
                    .patch(&user_url)
                    .json(&json!({ "passwordHash": new_hash }))
                    .send()
                    .await;
            }
        } else {
            return Err("Mật khẩu không chính xác.".to_string());
        }
    }

    let display_name = val
        .get("displayName")
        .and_then(|x| x.as_str())
        .filter(|s| !s.trim().is_empty())
        .unwrap_or(&clean_username)
        .to_string();
    let role = val
        .get("role")
        .and_then(|x| x.as_str())
        .unwrap_or("member")
        .to_string();

    let auth_user = AuthUser {
        username: clean_username.clone(),
        display_name,
        role,
    };

    db.set_auth_user(Some(auth_user.clone()))?;

    // Pull & merge cloud watchProgress + myList from web lixfnet.cv immediately!
    if let Some(wp_obj) = val.get("watchProgress").and_then(|x| x.as_object()) {
        let cloud_records = parse_cloud_watch_progress(wp_obj);
        let _ = db.merge_cloud_watch_progress(cloud_records);
    }
    if let Some(ml_obj) = val.get("myList").and_then(|x| x.as_object()) {
        let cloud_my_list = parse_cloud_my_list(ml_obj);
        let _ = db.replace_my_list_from_cloud(cloud_my_list);
    }

    Ok(auth_user)
}

pub async fn sync_watch_progress_from_cloud(
    client: &Client,
    db: &LocalDatabase,
    username: &str,
) -> Result<(), String> {
    let cfg = load_firebase_config()?;
    let token = get_access_token(client, &cfg).await?;
    let wp_url = format!(
        "{}/lixfnet/users/{}/watchProgress.json?access_token={}",
        cfg.database_url,
        urlencoding::encode(username),
        urlencoding::encode(&token)
    );
    let ml_url = format!(
        "{}/lixfnet/users/{}/myList.json?access_token={}",
        cfg.database_url,
        urlencoding::encode(username),
        urlencoding::encode(&token)
    );
    let (wp_resp, ml_resp) = tokio::join!(client.get(&wp_url).send(), client.get(&ml_url).send());

    if let Ok(resp) = wp_resp {
        if resp.status().is_success() {
            if let Ok(val) = resp.json::<Value>().await {
                if let Some(obj) = val.as_object() {
                    let records = parse_cloud_watch_progress(obj);
                    let _ = db.merge_cloud_watch_progress(records);
                }
            }
        }
    }
    if let Ok(resp) = ml_resp {
        if resp.status().is_success() {
            if let Ok(val) = resp.json::<Value>().await {
                if let Some(obj) = val.as_object() {
                    let items = parse_cloud_my_list(obj);
                    let _ = db.replace_my_list_from_cloud(items);
                } else if val.is_null() {
                    let _ = db.replace_my_list_from_cloud(Vec::new());
                }
            }
        }
    }
    Ok(())
}

pub async fn delete_watch_progress_from_cloud(
    client: &Client,
    username: &str,
    movie_slug: &str,
    cloud_key: Option<&str>,
) -> Result<(), String> {
    let cfg = load_firebase_config()?;
    let token = get_access_token(client, &cfg).await?;
    let mut keys = Vec::new();
    let k1 = sanitize_firebase_key(movie_slug);
    if !k1.is_empty() {
        keys.push(k1);
    }
    if let Some(ck) = cloud_key {
        let k2 = sanitize_firebase_key(ck);
        if !k2.is_empty() && !keys.iter().any(|x| x == &k2) {
            keys.push(k2);
        }
    }
    for key in keys {
        let url = format!(
            "{}/lixfnet/users/{}/watchProgress/{}.json?access_token={}",
            cfg.database_url,
            urlencoding::encode(username),
            urlencoding::encode(&key),
            urlencoding::encode(&token)
        );
        let _ = client.delete(&url).send().await;
    }
    Ok(())
}

pub async fn sync_my_list_item_to_cloud(
    client: &Client,
    username: &str,
    movie: &MovieCard,
    added: bool,
) -> Result<(), String> {
    let cfg = load_firebase_config()?;
    let token = get_access_token(client, &cfg).await?;
    let raw_key = if !movie.slug.is_empty() {
        movie.slug.as_str()
    } else {
        movie.id.as_str()
    };
    let key = sanitize_firebase_key(raw_key);
    if key.is_empty() {
        return Ok(());
    }
    let url = format!(
        "{}/lixfnet/users/{}/myList/{}.json?access_token={}",
        cfg.database_url,
        urlencoding::encode(username),
        urlencoding::encode(&key),
        urlencoding::encode(&token)
    );
    if added {
        let payload = json!({
            "id": movie.slug,
            "slug": movie.slug,
            "title": movie.title,
            "subTitle": movie.sub_title,
            "type": if movie.movie_type == "series" { "series" } else { "movie" },
            "year": movie.year,
            "quality": movie.quality,
            "lang": movie.lang,
            "episodeCurrent": movie.episode_current,
            "posterUrl": movie.poster_url,
            "backdropUrl": movie.backdrop_url,
            "logoUrl": movie.logo_url,
            "genres": movie.genres,
            "country": movie.country,
            "tmdbId": movie.tmdb_id,
        });
        let _ = client.put(&url).json(&payload).send().await;
    } else {
        let _ = client.delete(&url).send().await;
    }
    Ok(())
}

pub async fn push_watch_progress_to_cloud(
    client: &Client,
    username: &str,
    rec: &WatchProgressRecord,
) -> Result<(), String> {
    let cfg = load_firebase_config()?;
    let token = get_access_token(client, &cfg).await?;
    let key = sanitize_firebase_key(&rec.movie_slug);
    let url = format!(
        "{}/lixfnet/users/{}/watchProgress/{}.json?access_token={}",
        cfg.database_url,
        urlencoding::encode(username),
        urlencoding::encode(&key),
        urlencoding::encode(&token)
    );

    // Payload 100% compatible with BOTH web `lixfnet.cv` (WatchProgress interface) AND `LixfnetWinUI`
    let clean_m3u8 = if rec.is_offline {
        ""
    } else if rec.m3u8_url.starts_with("http://127.0.0.1:") {
        ""
    } else {
        rec.m3u8_url.as_str()
    };
    let payload = json!({
        "movieId": rec.movie_slug,
        "movieSlug": rec.movie_slug,
        "episodeTitle": rec.episode_name,
        "episodeName": rec.episode_name,
        "serverName": rec.server_name,
        "episodeM3u8": clean_m3u8,
        "m3u8Url": clean_m3u8,
        "currentTime": rec.current_time_sec,
        "duration": rec.duration_sec,
        "progressPercent": rec.progress_percent,
        "updatedAt": rec.updated_at,
        "movie": {
            "id": rec.movie_slug,
            "slug": rec.movie_slug,
            "title": rec.movie_title,
            "subTitle": rec.sub_title,
            "posterUrl": rec.poster_url,
            "backdropUrl": rec.backdrop_url
        }
    });

    let _ = client.patch(&url).json(&payload).send().await;
    Ok(())
}

pub async fn change_password(
    client: &Client,
    db: &LocalDatabase,
    old_password: &str,
    new_password: &str,
) -> Result<(), String> {
    let user = db
        .get_auth_user()
        .ok_or_else(|| "Bạn cần đăng nhập để đổi mật khẩu.".to_string())?;

    if new_password.len() < 4 {
        return Err("Mật khẩu mới phải có tối thiểu 4 ký tự.".to_string());
    }
    if old_password == new_password {
        return Err("Mật khẩu mới không được trùng mật khẩu cũ.".to_string());
    }

    let cfg = load_firebase_config()?;
    let token = get_access_token(client, &cfg).await?;
    let user_url = format!(
        "{}/lixfnet/users/{}.json?access_token={}",
        cfg.database_url,
        urlencoding::encode(&user.username),
        urlencoding::encode(&token)
    );

    let resp = client
        .get(&user_url)
        .send()
        .await
        .map_err(|e| format!("Lỗi kết nối Firebase: {}", e))?;
    let val: Value = resp
        .json()
        .await
        .map_err(|e| format!("Lỗi đọc thông tin tài khoản: {}", e))?;
    let stored_hash = val
        .get("passwordHash")
        .and_then(|x| x.as_str())
        .unwrap_or("");

    let ok = bcrypt::verify(old_password, stored_hash).unwrap_or(false) || stored_hash == old_password;
    if !ok {
        return Err("Mật khẩu hiện tại không chính xác.".to_string());
    }

    let new_hash = bcrypt::hash(new_password, 10)
        .map_err(|e| format!("Lỗi mã hóa mật khẩu mới: {}", e))?;

    let patch_resp = client
        .patch(&user_url)
        .json(&json!({
            "passwordHash": new_hash,
            "updatedAt": now_unix_secs().to_string(),
        }))
        .send()
        .await
        .map_err(|e| format!("Lỗi cập nhật mật khẩu lên Firebase: {}", e))?;

    if !patch_resp.status().is_success() {
        return Err(format!("Không thể lưu mật khẩu mới (HTTP {})", patch_resp.status()));
    }
    Ok(())
}

fn parse_cloud_watch_progress(
    obj: &serde_json::Map<String, Value>,
) -> Vec<WatchProgressRecord> {
    let mut list = Vec::new();
    for (k, v) in obj {
        let Some(m) = v.as_object() else { continue };
        let movie_obj = m.get("movie").and_then(|x| x.as_object());

        // Prefer PhimAPI slug if available inside `movie.sourceSlugs.phimapi`, else `movieSlug` / `movie.slug` / key
        let movie_slug = movie_obj
            .and_then(|o| o.get("sourceSlugs"))
            .and_then(|s| s.get("phimapi"))
            .and_then(|x| x.as_str())
            .filter(|s| !s.trim().is_empty())
            .or_else(|| m.get("movieSlug").and_then(|x| x.as_str()).filter(|s| !s.trim().is_empty()))
            .or_else(|| movie_obj.and_then(|o| o.get("slug")).and_then(|x| x.as_str()).filter(|s| !s.trim().is_empty()))
            .or_else(|| m.get("slug").and_then(|x| x.as_str()).filter(|s| !s.trim().is_empty()))
            .unwrap_or(k)
            .trim()
            .to_string();
        if movie_slug.is_empty() {
            continue;
        }

        let movie_title = m
            .get("movieTitle")
            .or_else(|| movie_obj.and_then(|o| o.get("title")))
            .and_then(|x| x.as_str())
            .unwrap_or(&movie_slug)
            .to_string();
        let sub_title = m
            .get("subTitle")
            .or_else(|| movie_obj.and_then(|o| o.get("subTitle")))
            .and_then(|x| x.as_str())
            .unwrap_or("")
            .to_string();
        let poster_url = m
            .get("posterUrl")
            .or_else(|| movie_obj.and_then(|o| o.get("posterUrl")))
            .and_then(|x| x.as_str())
            .unwrap_or("")
            .to_string();
        let backdrop_url = m
            .get("backdropUrl")
            .or_else(|| movie_obj.and_then(|o| o.get("backdropUrl")))
            .and_then(|x| x.as_str())
            .filter(|s| !s.trim().is_empty())
            .unwrap_or(&poster_url)
            .to_string();

        // Exact web WatchProgress field: `episodeTitle` (e.g. "Tập 23", "Tập 2", "Bản Full")
        let episode_name = m
            .get("episodeTitle")
            .or_else(|| m.get("episodeName"))
            .or_else(|| m.get("episodeNumber"))
            .and_then(|x| x.as_str())
            .filter(|s| !s.trim().is_empty())
            .unwrap_or("Full")
            .trim()
            .to_string();
        let server_name = m
            .get("serverName")
            .and_then(|x| x.as_str())
            .filter(|s| !s.trim().is_empty())
            .unwrap_or("Vietsub")
            .to_string();

        // Exact web WatchProgress field: `episodeM3u8` (plus fallback extract from `episodeEmbed` `?url=...m3u8`)
        let mut m3u8_url = m
            .get("episodeM3u8")
            .or_else(|| m.get("m3u8Url"))
            .or_else(|| movie_obj.and_then(|o| o.get("m3u8Url")))
            .and_then(|x| x.as_str())
            .unwrap_or("")
            .trim()
            .to_string();
        if m3u8_url.is_empty() {
            if let Some(embed) = m.get("episodeEmbed").and_then(|x| x.as_str()) {
                if let Some(q) = embed.split_once("url=").map(|x| x.1) {
                    let raw_u = q.split('&').next().unwrap_or("");
                    if let Ok(decoded) = urlencoding::decode(raw_u) {
                        if decoded.contains(".m3u8") {
                            m3u8_url = decoded.into_owned();
                        }
                    }
                }
            }
        }
        // Never persist ephemeral localhost URLs from old sessions
        if m3u8_url.starts_with("http://127.0.0.1:") {
            m3u8_url.clear();
        }

        let current_time_sec = m
            .get("currentTime")
            .or_else(|| m.get("currentTimeSec"))
            .and_then(|x| x.as_f64())
            .unwrap_or(0.0);
        let duration_sec = m
            .get("duration")
            .or_else(|| m.get("durationSec"))
            .and_then(|x| x.as_f64())
            .unwrap_or(0.0);
        let progress_percent = m
            .get("progressPercent")
            .or_else(|| m.get("progress"))
            .and_then(|x| x.as_f64())
            .unwrap_or_else(|| {
                if duration_sec > 0.0 {
                    (current_time_sec / duration_sec * 100.0).clamp(0.0, 100.0)
                } else {
                    0.0
                }
            });
        let updated_at = m
            .get("updatedAt")
            .and_then(|x| x.as_i64())
            .unwrap_or(0);

        list.push(WatchProgressRecord {
            movie_slug,
            movie_title,
            sub_title,
            poster_url,
            backdrop_url,
            episode_name,
            server_name,
            m3u8_url,
            current_time_sec,
            duration_sec,
            progress_percent,
            is_offline: false,
            offline_download_id: None,
            updated_at,
            cloud_key: Some(k.clone()),
        });
    }
    list
}

fn parse_cloud_my_list(obj: &serde_json::Map<String, Value>) -> Vec<MovieCard> {
    let mut out = Vec::new();
    for (k, v) in obj {
        let Some(m) = v.as_object() else { continue };
        let slug = m
            .get("sourceSlugs")
            .and_then(|s| s.get("phimapi"))
            .and_then(|x| x.as_str())
            .filter(|s| !s.trim().is_empty())
            .or_else(|| m.get("slug").and_then(|x| x.as_str()).filter(|s| !s.trim().is_empty()))
            .unwrap_or(k)
            .trim()
            .to_string();
        if slug.is_empty() {
            continue;
        }
        let title = m
            .get("title")
            .or_else(|| m.get("name"))
            .and_then(|x| x.as_str())
            .unwrap_or(&slug)
            .trim()
            .to_string();
        let sub_title = m
            .get("subTitle")
            .or_else(|| m.get("origin_name"))
            .and_then(|x| x.as_str())
            .unwrap_or("")
            .trim()
            .to_string();
        let raw_type = m
            .get("type")
            .or_else(|| m.get("movieType"))
            .and_then(|x| x.as_str())
            .unwrap_or("movie");
        let movie_type = if raw_type == "series" || raw_type == "tv" {
            "series".to_string()
        } else {
            "movie".to_string()
        };
        let year = m
            .get("year")
            .and_then(|x| x.as_i64().or_else(|| x.as_str().and_then(|s| s.parse().ok())))
            .unwrap_or(0) as i32;
        let poster_url = m
            .get("posterUrl")
            .and_then(|x| x.as_str())
            .unwrap_or("")
            .to_string();
        let backdrop_url = m
            .get("backdropUrl")
            .and_then(|x| x.as_str())
            .filter(|s| !s.trim().is_empty())
            .unwrap_or(&poster_url)
            .to_string();
        let logo_url = m
            .get("logoUrl")
            .and_then(|x| x.as_str())
            .filter(|s| !s.trim().is_empty())
            .map(|s| s.to_string());
        let genres = m
            .get("genres")
            .and_then(|g| g.as_array())
            .map(|a| a.iter().filter_map(|x| x.as_str().map(|s| s.to_string())).collect())
            .unwrap_or_default();
        let tmdb_id = m.get("tmdbId").and_then(|x| {
            x.as_i64()
                .map(|n| n.to_string())
                .or_else(|| x.as_str().map(|s| s.to_string()))
        });

        out.push(MovieCard {
            id: m.get("id").and_then(|x| x.as_str()).unwrap_or(&slug).to_string(),
            slug,
            title,
            sub_title,
            movie_type,
            year,
            quality: m.get("quality").and_then(|x| x.as_str()).unwrap_or("FHD").to_string(),
            lang: m.get("lang").and_then(|x| x.as_str()).unwrap_or("Vietsub").to_string(),
            episode_current: m
                .get("episodeCurrent")
                .and_then(|x| x.as_str())
                .unwrap_or("Full")
                .to_string(),
            poster_url,
            backdrop_url,
            logo_url,
            ribbon: None,
            tmdb_id,
            tmdb_type: None,
            rating: m.get("rating").and_then(|x| x.as_f64()).unwrap_or(0.0),
            genres,
            country: m.get("country").and_then(|x| x.as_str()).unwrap_or("").to_string(),
            country_slug: String::new(),
            rank: None,
            platform: None,
            platform_name: None,
        });
    }
    out
}
