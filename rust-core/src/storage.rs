use crate::models::{AuthUser, DownloadRecord, HomeCatalogResponse, MovieCard, WatchProgressRecord};
use serde::{Deserialize, Serialize};
use std::collections::HashMap;
use std::path::{Path, PathBuf};
use std::sync::Mutex;

#[derive(Debug, Default, Serialize, Deserialize)]
struct StoreSnapshot {
    downloads: HashMap<String, DownloadRecord>,
    watch_progress: HashMap<String, WatchProgressRecord>,
    #[serde(default)]
    my_list: HashMap<String, MovieCard>,
    #[serde(default)]
    auth_user: Option<AuthUser>,
}

/// Pure-Rust crash-safe atomic JSON database (zero C compiler dependencies).
/// Stores offline downloads index & watch progress in `%LocalAppData%\LixfnetWinUI\store.json`.
pub struct LocalDatabase {
    state: Mutex<StoreSnapshot>,
    store_path: PathBuf,
    pub data_dir: PathBuf,
    pub downloads_dir: PathBuf,
}

impl LocalDatabase {
    pub fn open() -> Result<Self, String> {
        let base_dir = dirs::data_local_dir()
            .unwrap_or_else(|| PathBuf::from("."))
            .join("LixfnetWinUI");
        let downloads_dir = base_dir.join("downloads");
        std::fs::create_dir_all(&downloads_dir)
            .map_err(|e| format!("Không thể tạo thư mục lưu trữ: {}", e))?;

        let store_path = base_dir.join("store.json");
        let mut snapshot: StoreSnapshot = if store_path.exists() {
            std::fs::read_to_string(&store_path)
                .ok()
                .and_then(|s| serde_json::from_str(&s).ok())
                .unwrap_or_default()
        } else {
            StoreSnapshot::default()
        };

        // Any download interrupted by app exit becomes paused so user can resume cleanly
        let mut dirty = false;
        for rec in snapshot.downloads.values_mut() {
            if rec.status == "downloading" || rec.status == "queued" {
                rec.status = "paused".to_string();
                rec.speed_bytes_per_sec = 0;
                dirty = true;
            }
        }

        let db = Self {
            state: Mutex::new(snapshot),
            store_path,
            data_dir: base_dir,
            downloads_dir,
        };
        if dirty {
            let _ = db.flush();
        }
        Ok(db)
    }

    fn flush(&self) -> Result<(), String> {
        let guard = self.state.lock().map_err(|_| "Store lock poisoned".to_string())?;
        self.write_snapshot_locked(&guard)
    }

    fn write_snapshot_locked(&self, snapshot: &StoreSnapshot) -> Result<(), String> {
        let json = serde_json::to_string_pretty(snapshot)
            .map_err(|e| format!("Lỗi serialize store: {}", e))?;
        let tmp_path = self.store_path.with_extension("json.tmp");
        std::fs::write(&tmp_path, json.as_bytes())
            .map_err(|e| format!("Lỗi ghi store.json.tmp: {}", e))?;
        std::fs::rename(&tmp_path, &self.store_path)
            .map_err(|e| format!("Lỗi lưu store.json: {}", e))?;
        Ok(())
    }

    pub fn download_dir_for(&self, id: &str) -> PathBuf {
        self.downloads_dir.join(id)
    }

    pub fn upsert_download(&self, rec: &DownloadRecord) -> Result<(), String> {
        let mut guard = self.state.lock().map_err(|_| "Store lock poisoned".to_string())?;
        guard.downloads.insert(rec.id.clone(), rec.clone());
        self.write_snapshot_locked(&guard)
    }

    pub fn list_downloads(&self) -> Result<Vec<DownloadRecord>, String> {
        let guard = self.state.lock().map_err(|_| "Store lock poisoned".to_string())?;
        let mut list: Vec<DownloadRecord> = guard.downloads.values().cloned().collect();
        list.sort_by(|a, b| b.created_at.cmp(&a.created_at));
        Ok(list)
    }

    pub fn get_download(&self, id: &str) -> Result<Option<DownloadRecord>, String> {
        let guard = self.state.lock().map_err(|_| "Store lock poisoned".to_string())?;
        Ok(guard.downloads.get(id).cloned())
    }

    pub fn delete_download(&self, id: &str) -> Result<(), String> {
        {
            let mut guard = self.state.lock().map_err(|_| "Store lock poisoned".to_string())?;
            guard.downloads.remove(id);
            self.write_snapshot_locked(&guard)?;
        }
        let dir = self.download_dir_for(id);
        if Path::new(&dir).exists() {
            let _ = std::fs::remove_dir_all(&dir);
        }
        Ok(())
    }

    pub fn upsert_watch_progress(&self, rec: &WatchProgressRecord) -> Result<(), String> {
        let mut guard = self.state.lock().map_err(|_| "Store lock poisoned".to_string())?;
        guard.watch_progress.insert(rec.movie_slug.clone(), rec.clone());
        self.write_snapshot_locked(&guard)
    }

    pub fn list_watch_progress(&self) -> Result<Vec<WatchProgressRecord>, String> {
        let guard = self.state.lock().map_err(|_| "Store lock poisoned".to_string())?;
        let mut list: Vec<WatchProgressRecord> = guard.watch_progress.values().cloned().collect();
        list.sort_by(|a, b| b.updated_at.cmp(&a.updated_at));
        list.truncate(30);
        Ok(list)
    }

    pub fn remove_watch_progress(&self, movie_slug: &str) -> Result<Option<String>, String> {
        let mut guard = self.state.lock().map_err(|_| "Store lock poisoned".to_string())?;
        let mut removed_cloud_key: Option<String> = None;
        if let Some(rec) = guard.watch_progress.remove(movie_slug) {
            removed_cloud_key = rec.cloud_key;
            self.write_snapshot_locked(&guard)?;
        } else {
            // Case-insensitive fallback removal
            let found_key = guard
                .watch_progress
                .keys()
                .find(|k| k.eq_ignore_ascii_case(movie_slug))
                .cloned();
            if let Some(k) = found_key {
                if let Some(rec) = guard.watch_progress.remove(&k) {
                    removed_cloud_key = rec.cloud_key;
                    self.write_snapshot_locked(&guard)?;
                }
            }
        }
        Ok(removed_cloud_key)
    }

    pub fn list_my_list(&self) -> Result<Vec<MovieCard>, String> {
        let guard = self.state.lock().map_err(|_| "Store lock poisoned".to_string())?;
        let mut list: Vec<MovieCard> = guard.my_list.values().cloned().collect();
        list.sort_by(|a, b| b.year.cmp(&a.year).then_with(|| a.title.cmp(&b.title)));
        Ok(list)
    }

    pub fn toggle_my_list(&self, movie: &MovieCard) -> Result<bool, String> {
        let mut guard = self.state.lock().map_err(|_| "Store lock poisoned".to_string())?;
        let key = if !movie.slug.is_empty() {
            movie.slug.clone()
        } else {
            movie.id.clone()
        };
        if key.is_empty() {
            return Err("Thiếu slug phim".to_string());
        }
        let added = if guard.my_list.contains_key(&key) {
            guard.my_list.remove(&key);
            false
        } else {
            guard.my_list.insert(key, movie.clone());
            true
        };
        self.write_snapshot_locked(&guard)?;
        Ok(added)
    }

    pub fn replace_my_list_from_cloud(&self, incoming: Vec<MovieCard>) -> Result<(), String> {
        let mut guard = self.state.lock().map_err(|_| "Store lock poisoned".to_string())?;
        let mut next = HashMap::new();
        for m in incoming {
            let key = if !m.slug.is_empty() { m.slug.clone() } else { m.id.clone() };
            if !key.is_empty() {
                next.insert(key, m);
            }
        }
        guard.my_list = next;
        self.write_snapshot_locked(&guard)
    }

    pub fn merge_cloud_watch_progress(&self, incoming: Vec<WatchProgressRecord>) -> Result<(), String> {
        let mut guard = self.state.lock().map_err(|_| "Store lock poisoned".to_string())?;
        let mut changed = false;
        for mut rec in incoming {
            if rec.movie_slug.is_empty() {
                continue;
            }
            // Keep local offline status if this movie is downloaded on this PC
            if let Some(dl) = guard.downloads.values().find(|d| {
                d.status == "completed" && d.movie_slug.eq_ignore_ascii_case(&rec.movie_slug)
            }) {
                rec.is_offline = true;
                rec.offline_download_id = Some(dl.id.clone());
            }

            let should_insert = match guard.watch_progress.get(&rec.movie_slug) {
                Some(existing) => {
                    // Replace if cloud record is newer OR if existing entry is missing episodeM3u8 / episodeName
                    rec.updated_at >= existing.updated_at
                        || (existing.m3u8_url.is_empty() && !rec.m3u8_url.is_empty())
                        || (existing.episode_name == "Full" && rec.episode_name != "Full")
                }
                None => true,
            };
            if should_insert {
                guard.watch_progress.insert(rec.movie_slug.clone(), rec);
                changed = true;
            }
        }
        if changed {
            self.write_snapshot_locked(&guard)?;
        }
        Ok(())
    }

    pub fn get_auth_user(&self) -> Option<AuthUser> {
        let guard = self.state.lock().ok()?;
        guard.auth_user.clone()
    }

    pub fn set_auth_user(&self, user: Option<AuthUser>) -> Result<(), String> {
        let mut guard = self.state.lock().map_err(|_| "Store lock poisoned".to_string())?;
        guard.auth_user = user;
        self.write_snapshot_locked(&guard)
    }

    pub fn load_cached_home_catalog(&self) -> Option<HomeCatalogResponse> {
        let cache_path = self.data_dir.join("home_cache.json");
        let meta = std::fs::metadata(&cache_path).ok()?;
        // Expire disk cache after 24 hours so stale banners never linger forever
        if let Ok(modified) = meta.modified() {
            if let Ok(age) = modified.elapsed() {
                if age.as_secs() > 86_400 {
                    return None;
                }
            }
        }
        let raw = std::fs::read_to_string(&cache_path).ok()?;
        let parsed: HomeCatalogResponse = serde_json::from_str(&raw).ok()?;
        if parsed.rows.is_empty() && parsed.newly_updated.is_empty() {
            return None;
        }
        Some(parsed)
    }

    pub fn save_cached_home_catalog(&self, catalog: &HomeCatalogResponse) {
        if catalog.rows.is_empty() && catalog.newly_updated.is_empty() {
            return;
        }
        if let Ok(json) = serde_json::to_string(catalog) {
            let cache_path = self.data_dir.join("home_cache.json");
            let tmp_path = self.data_dir.join("home_cache.json.tmp");
            if std::fs::write(&tmp_path, json.as_bytes()).is_ok() {
                let _ = std::fs::rename(&tmp_path, &cache_path);
            }
        }
    }
}
