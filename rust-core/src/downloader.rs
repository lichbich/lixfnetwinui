use crate::m3u8_filter::{
    parse_and_clean_media_playlist, pick_best_variant_url, render_media_playlist,
};
use crate::models::{DownloadRecord, StartDownloadRequest};
use crate::storage::LocalDatabase;
use reqwest::Client;
use std::collections::HashMap;
use std::sync::atomic::{AtomicBool, AtomicI64, Ordering};
use std::sync::{Arc, Mutex};
use std::time::{Instant, SystemTime, UNIX_EPOCH};
use tokio::sync::Semaphore;

const MAX_CONCURRENT_SEGMENTS: usize = 12;

fn now_ms() -> i64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_millis() as i64)
        .unwrap_or(0)
}

fn sanitize_id(input: &str) -> String {
    input
        .chars()
        .map(|c| {
            if c.is_ascii_alphanumeric() || c == '-' || c == '_' {
                c.to_ascii_lowercase()
            } else {
                '_'
            }
        })
        .collect()
}

pub struct DownloadManager {
    client: Client,
    db: Arc<LocalDatabase>,
    pause_flags: Mutex<HashMap<String, Arc<AtomicBool>>>,
}

impl DownloadManager {
    pub fn new(client: Client, db: Arc<LocalDatabase>) -> Self {
        Self {
            client,
            db,
            pause_flags: Mutex::new(HashMap::new()),
        }
    }

    pub fn make_download_id(slug: &str, episode_name: &str, server_name: &str) -> String {
        sanitize_id(&format!("{}__{}__{}", slug, episode_name, server_name))
    }

    pub fn start_or_resume(
        self: &Arc<Self>,
        rt: &tokio::runtime::Handle,
        req: StartDownloadRequest,
    ) -> Result<DownloadRecord, String> {
        if req.m3u8_url.trim().is_empty() {
            return Err("Tập phim này không có link HLS (.m3u8) để tải offline.".to_string());
        }

        let id = Self::make_download_id(&req.movie_slug, &req.episode_name, &req.server_name);
        let dir = self.db.download_dir_for(&id);
        std::fs::create_dir_all(&dir).map_err(|e| format!("Lỗi tạo thư mục tải: {}", e))?;

        let existing = self.db.get_download(&id)?;
        let now = now_ms();
        let rec = if let Some(mut old) = existing {
            if old.status == "completed" && std::path::Path::new(&old.local_m3u8_path).exists() {
                return Ok(old);
            }
            old.status = "downloading".to_string();
            old.error_message = None;
            old.updated_at = now;
            old
        } else {
            DownloadRecord {
                id: id.clone(),
                movie_slug: req.movie_slug,
                movie_title: req.movie_title,
                sub_title: req.sub_title,
                episode_name: req.episode_name,
                server_name: req.server_name,
                poster_local_path: String::new(),
                poster_url: req.poster_url,
                source_m3u8_url: req.m3u8_url,
                local_m3u8_path: dir.join("index.m3u8").to_string_lossy().to_string(),
                status: "downloading".to_string(),
                progress_percent: 0.0,
                completed_segments: 0,
                total_segments: 0,
                downloaded_bytes: 0,
                speed_bytes_per_sec: 0,
                error_message: None,
                created_at: now,
                updated_at: now,
            }
        };

        self.db.upsert_download(&rec)?;

        let pause_flag = Arc::new(AtomicBool::new(false));
        {
            let mut map = self.pause_flags.lock().unwrap();
            map.insert(id.clone(), pause_flag.clone());
        }

        let mgr = Arc::clone(self);
        let rec_clone = rec.clone();
        rt.spawn(async move {
            mgr.run_download_task(rec_clone, pause_flag).await;
        });

        Ok(rec)
    }

    pub fn pause_download(&self, id: &str) -> Result<(), String> {
        {
            let map = self.pause_flags.lock().unwrap();
            if let Some(flag) = map.get(id) {
                flag.store(true, Ordering::SeqCst);
            }
        }
        if let Some(mut rec) = self.db.get_download(id)? {
            if rec.status == "downloading" || rec.status == "queued" {
                rec.status = "paused".to_string();
                rec.speed_bytes_per_sec = 0;
                rec.updated_at = now_ms();
                self.db.upsert_download(&rec)?;
            }
        }
        Ok(())
    }

    pub fn resume_download(
        self: &Arc<Self>,
        rt: &tokio::runtime::Handle,
        id: &str,
    ) -> Result<DownloadRecord, String> {
        let Some(rec) = self.db.get_download(id)? else {
            return Err("Không tìm thấy tác vụ tải này.".to_string());
        };
        let req = StartDownloadRequest {
            movie_slug: rec.movie_slug,
            movie_title: rec.movie_title,
            sub_title: rec.sub_title,
            episode_name: rec.episode_name,
            server_name: rec.server_name,
            poster_url: rec.poster_url,
            m3u8_url: rec.source_m3u8_url,
        };
        self.start_or_resume(rt, req)
    }

    pub fn delete_download(&self, id: &str) -> Result<(), String> {
        {
            let mut map = self.pause_flags.lock().unwrap();
            if let Some(flag) = map.remove(id) {
                flag.store(true, Ordering::SeqCst);
            }
        }
        self.db.delete_download(id)
    }

    async fn run_download_task(
        self: Arc<Self>,
        mut rec: DownloadRecord,
        pause_flag: Arc<AtomicBool>,
    ) {
        let dir = self.db.download_dir_for(&rec.id);

        // 1. Download poster locally so offline library works with 0 internet
        if !rec.poster_url.is_empty() {
            let poster_path = dir.join("poster.jpg");
            if !poster_path.exists() {
                if let Ok(resp) = self.client.get(&rec.poster_url).send().await {
                    if let Ok(bytes) = resp.bytes().await {
                        if tokio::fs::write(&poster_path, &bytes).await.is_ok() {
                            rec.poster_local_path = poster_path.to_string_lossy().to_string();
                        }
                    }
                }
            } else {
                rec.poster_local_path = poster_path.to_string_lossy().to_string();
            }
        }

        // 2. Fetch and resolve Master -> Media M3U8 playlist
        let (media_url, media_text) = match self.resolve_media_playlist(&rec.source_m3u8_url).await {
            Ok(pair) => pair,
            Err(e) => {
                rec.status = "failed".to_string();
                rec.error_message = Some(e);
                rec.speed_bytes_per_sec = 0;
                rec.updated_at = now_ms();
                let _ = self.db.upsert_download(&rec);
                return;
            }
        };

        let cleaned = parse_and_clean_media_playlist(&media_text, &media_url);
        if cleaned.segments.is_empty() {
            rec.status = "failed".to_string();
            rec.error_message = Some("Playlist không có phân đoạn video hợp lệ.".to_string());
            rec.speed_bytes_per_sec = 0;
            rec.updated_at = now_ms();
            let _ = self.db.upsert_download(&rec);
            return;
        }

        // 3. Download any AES-128 encryption keys referenced in `#EXT-X-KEY`
        let mut key_map: HashMap<String, String> = HashMap::new();
        let mut key_idx: usize = 0;
        for seg in &cleaned.segments {
            if let Some(ref key_line) = seg.key_line {
                if let Some(uri) = extract_key_uri(key_line) {
                    if !key_map.contains_key(&uri) {
                        let key_file_name = format!("key_{}.key", key_idx);
                        key_idx += 1;
                        let key_path = dir.join(&key_file_name);
                        if !key_path.exists() {
                            if let Ok(resp) = self.client.get(&uri).send().await {
                                if let Ok(bytes) = resp.bytes().await {
                                    let _ = tokio::fs::write(&key_path, &bytes).await;
                                }
                            }
                        }
                        key_map.insert(uri, key_file_name);
                    }
                }
            }
        }

        // 4. Download all `.ts` segments concurrently (12 parallel workers), skipping already-downloaded files (Resume!)
        let total_segments = cleaned.segments.len() as i64;
        rec.total_segments = total_segments;
        let _ = self.db.upsert_download(&rec);

        let completed_count = Arc::new(AtomicI64::new(0));
        let downloaded_bytes = Arc::new(AtomicI64::new(0));
        let failed_flag = Arc::new(AtomicBool::new(false));
        let sem = Arc::new(Semaphore::new(MAX_CONCURRENT_SEGMENTS));
        let started_at = Instant::now();
        let bytes_in_this_session = Arc::new(AtomicI64::new(0));

        // Pre-count already completed segments on disk (for instant Resume)
        for idx in 0..cleaned.segments.len() {
            let seg_path = dir.join(format!("seg_{:05}.ts", idx));
            if let Ok(meta) = std::fs::metadata(&seg_path) {
                if meta.len() > 128 {
                    completed_count.fetch_add(1, Ordering::Relaxed);
                    downloaded_bytes.fetch_add(meta.len() as i64, Ordering::Relaxed);
                }
            }
        }

        let mut handles = Vec::with_capacity(cleaned.segments.len());

        for (idx, seg) in cleaned.segments.iter().enumerate() {
            let seg_path = dir.join(format!("seg_{:05}.ts", idx));
            if let Ok(meta) = std::fs::metadata(&seg_path) {
                if meta.len() > 128 {
                    continue;
                }
            }

            let permit = match sem.clone().acquire_owned().await {
                Ok(p) => p,
                Err(_) => break,
            };

            if pause_flag.load(Ordering::SeqCst) {
                drop(permit);
                break;
            }

            let client = self.client.clone();
            let seg_url = seg.url.clone();
            let pause_c = pause_flag.clone();
            let comp_c = completed_count.clone();
            let bytes_c = downloaded_bytes.clone();
            let sess_bytes_c = bytes_in_this_session.clone();
            let fail_c = failed_flag.clone();
            let db_c = self.db.clone();
            let mut rec_snap = rec.clone();

            let h = tokio::spawn(async move {
                let _permit = permit;
                if pause_c.load(Ordering::SeqCst) {
                    return;
                }

                // Retry up to 3 times per segment
                let mut ok = false;
                for _attempt in 0..3 {
                    if pause_c.load(Ordering::SeqCst) {
                        return;
                    }
                    if let Ok(resp) = client.get(&seg_url).send().await {
                        if resp.status().is_success() {
                            if let Ok(data) = resp.bytes().await {
                                if !data.is_empty() {
                                    let tmp_path = seg_path.with_extension("ts.part");
                                    if tokio::fs::write(&tmp_path, &data).await.is_ok()
                                        && tokio::fs::rename(&tmp_path, &seg_path).await.is_ok()
                                    {
                                        let len = data.len() as i64;
                                        let done = comp_c.fetch_add(1, Ordering::Relaxed) + 1;
                                        let total_b = bytes_c.fetch_add(len, Ordering::Relaxed) + len;
                                        let sess_b = sess_bytes_c.fetch_add(len, Ordering::Relaxed) + len;

                                        // Persist DB progress on first segment, every 2 segments, or on final segment for instant UI feedback
                                        if done == 1 || done % 2 == 0 || done == total_segments {
                                            let elapsed = started_at.elapsed().as_secs_f64().max(0.25);
                                            rec_snap.completed_segments = done;
                                            rec_snap.total_segments = total_segments;
                                            rec_snap.downloaded_bytes = total_b;
                                            rec_snap.speed_bytes_per_sec = (sess_b as f64 / elapsed) as i64;
                                            rec_snap.progress_percent =
                                                ((done as f64 / total_segments as f64) * 100.0).min(99.9);
                                            rec_snap.updated_at = now_ms();
                                            let _ = db_c.upsert_download(&rec_snap);
                                        }
                                        ok = true;
                                        break;
                                    }
                                }
                            }
                        }
                    }
                    tokio::time::sleep(std::time::Duration::from_millis(400)).await;
                }

                if !ok && !pause_c.load(Ordering::SeqCst) {
                    fail_c.store(true, Ordering::SeqCst);
                }
            });
            handles.push(h);
        }

        for h in handles {
            let _ = h.await;
        }

        // Remove active pause flag
        {
            let mut map = self.pause_flags.lock().unwrap();
            map.remove(&rec.id);
        }

        let final_done = completed_count.load(Ordering::Relaxed);
        let final_bytes = downloaded_bytes.load(Ordering::Relaxed);
        rec.completed_segments = final_done;
        rec.downloaded_bytes = final_bytes;
        rec.speed_bytes_per_sec = 0;
        rec.updated_at = now_ms();

        if pause_flag.load(Ordering::SeqCst) {
            rec.status = "paused".to_string();
            rec.progress_percent = (final_done as f64 / total_segments as f64) * 100.0;
            let _ = self.db.upsert_download(&rec);
            return;
        }

        if failed_flag.load(Ordering::SeqCst) || final_done < total_segments {
            rec.status = "failed".to_string();
            rec.error_message = Some(format!(
                "Tải thiếu phân đoạn ({}/{}). Bấm Tiếp tục để tải nốt.",
                final_done, total_segments
            ));
            rec.progress_percent = (final_done as f64 / total_segments as f64) * 100.0;
            let _ = self.db.upsert_download(&rec);
            return;
        }

        // 5. Write local self-contained `index.m3u8` referencing local `seg_XXXXX.ts` and `key_X.key`
        let local_playlist = render_media_playlist(
            &cleaned,
            |idx, _seg| format!("seg_{:05}.ts", idx),
            |key_line| {
                if let Some(uri) = extract_key_uri(key_line) {
                    if let Some(local_key) = key_map.get(&uri) {
                        return key_line.replace(&uri, local_key);
                    }
                }
                key_line.to_string()
            },
        );

        let local_m3u8_path = dir.join("index.m3u8");
        if let Err(e) = tokio::fs::write(&local_m3u8_path, local_playlist.as_bytes()).await {
            rec.status = "failed".to_string();
            rec.error_message = Some(format!("Không ghi được file index.m3u8: {}", e));
            let _ = self.db.upsert_download(&rec);
            return;
        }

        rec.local_m3u8_path = local_m3u8_path.to_string_lossy().to_string();
        rec.status = "completed".to_string();
        rec.progress_percent = 100.0;
        rec.error_message = None;
        let _ = self.db.upsert_download(&rec);
    }

    async fn resolve_media_playlist(&self, initial_url: &str) -> Result<(String, String), String> {
        let mut current_url = initial_url.to_string();
        for _depth in 0..4 {
            let resp = self
                .client
                .get(&current_url)
                .send()
                .await
                .map_err(|e| format!("Không thể tải M3U8: {}", e))?;
            if !resp.status().is_success() {
                return Err(format!("Máy chủ M3U8 trả về HTTP {}", resp.status()));
            }
            let final_url = resp.url().to_string();
            let text = resp
                .text()
                .await
                .map_err(|e| format!("Lỗi đọc nội dung M3U8: {}", e))?;

            if let Some(variant) = pick_best_variant_url(&text, &final_url) {
                current_url = variant;
                continue;
            }
            return Ok((final_url, text));
        }
        Err("Quá nhiều cấp Master Playlist M3U8.".to_string())
    }
}

fn extract_key_uri(line: &str) -> Option<String> {
    let start = line.find("URI=\"")?;
    let after = &line[start + 5..];
    let end = after.find('"')?;
    Some(after[..end].to_string())
}
