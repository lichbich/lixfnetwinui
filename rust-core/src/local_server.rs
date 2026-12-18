use crate::m3u8_filter::{
    parse_and_clean_media_playlist, pick_best_variant_url, render_media_playlist,
};
use crate::storage::LocalDatabase;
use reqwest::Client;
use serde::Serialize;
use std::io::Read;
use std::path::Path;
use std::sync::Arc;
use std::time::Duration;
use tokio::io::{AsyncReadExt, AsyncWriteExt};
use tokio::net::{TcpListener, TcpStream};

#[derive(Serialize)]
struct PreviewSegmentEntry {
    idx: usize,
    start: f64,
    end: f64,
    #[serde(skip_serializing_if = "Option::is_none")]
    path: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    url: Option<String>,
}

/// Starts a high-throughput localhost HTTP/1.1 Keep-Alive server on `127.0.0.1:<ephemeral_port>`:
/// - Supports HTTP/1.1 persistent Keep-Alive connections + `TCP_NODELAY` (sub-millisecond loopback seeks)
/// - Supports `Accept-Ranges: bytes` and `206 Partial Content` for Windows Media Foundation seeking
/// - Route 1: `GET /proxy/m3u8?url=<encoded>` -> Ad-free online HLS playlist
/// - Route 2: `GET /offline/<download_id>/<file>` -> 100% offline `index.m3u8`, `.ts` segments, `.key`, `poster.jpg`
pub async fn start_local_media_server(client: Client, db: Arc<LocalDatabase>) -> Result<u16, String> {
    let listener = TcpListener::bind("127.0.0.1:0")
        .await
        .map_err(|e| format!("Không thể mở cổng HTTP cục bộ: {}", e))?;
    let port = listener
        .local_addr()
        .map_err(|e| e.to_string())?
        .port();

    tokio::spawn(async move {
        loop {
            let Ok((stream, _addr)) = listener.accept().await else {
                continue;
            };
            // Critical on Windows loopback: disable Nagle's algorithm to eliminate 40-200ms stalls per segment!
            let _ = stream.set_nodelay(true);
            let client_c = client.clone();
            let db_c = db.clone();
            tokio::spawn(async move {
                let _ = handle_connection(stream, client_c, db_c).await;
            });
        }
    });

    Ok(port)
}

async fn handle_connection(
    mut stream: TcpStream,
    client: Client,
    db: Arc<LocalDatabase>,
) -> Result<(), std::io::Error> {
    let mut read_buf = Vec::with_capacity(4096);
    let mut chunk = [0u8; 4096];

    loop {
        // Read until end of HTTP headers (`\r\n\r\n`) with 15s keep-alive idle timeout
        let header_end = loop {
            if let Some(pos) = find_header_end(&read_buf) {
                break pos;
            }
            if read_buf.len() > 32 * 1024 {
                return Ok(());
            }
            let read_res = tokio::time::timeout(Duration::from_secs(15), stream.read(&mut chunk)).await;
            match read_res {
                Ok(Ok(0)) | Err(_) => return Ok(()),
                Ok(Ok(n)) => read_buf.extend_from_slice(&chunk[..n]),
                Ok(Err(e)) => return Err(e),
            }
        };

        let header_bytes = &read_buf[..header_end];
        let req_str = String::from_utf8_lossy(header_bytes).into_owned();
        // Consume the header bytes (keep any pipelined bytes for next loop iteration)
        read_buf.drain(..header_end + 4);

        let mut lines = req_str.lines();
        let first_line = lines.next().unwrap_or("");
        let mut parts = first_line.split_whitespace();
        let method = parts.next().unwrap_or("");
        let raw_target = parts.next().unwrap_or("/");
        let http_version = parts.next().unwrap_or("HTTP/1.1");

        let mut wants_close = http_version.eq_ignore_ascii_case("HTTP/1.0");
        let mut range_header: Option<String> = None;

        for line in lines {
            if let Some((name, value)) = line.split_once(':') {
                let name_l = name.trim().to_ascii_lowercase();
                let val = value.trim();
                if name_l == "connection" {
                    if val.to_ascii_lowercase().contains("close") {
                        wants_close = true;
                    } else if val.to_ascii_lowercase().contains("keep-alive") {
                        wants_close = false;
                    }
                } else if name_l == "range" {
                    range_header = Some(val.to_string());
                }
            }
        }

        let keep_alive = !wants_close;

        if method != "GET" && method != "HEAD" {
            write_response(
                &mut stream,
                405,
                "text/plain",
                b"Method Not Allowed",
                false,
                keep_alive,
                "no-cache",
                None,
            )
            .await?;
            if !keep_alive {
                return Ok(());
            }
            continue;
        }

        let is_head = method == "HEAD";

        // Route 1: Ad-free online HLS proxy `/proxy/m3u8?url=...`
        if raw_target.starts_with("/proxy/m3u8") {
            let query = raw_target.split_once('?').map(|x| x.1).unwrap_or("");
            let target_url = extract_query_param(query, "url");
            match target_url {
                None => {
                    write_response(
                        &mut stream,
                        400,
                        "text/plain",
                        b"Missing url parameter",
                        is_head,
                        keep_alive,
                        "no-cache",
                        None,
                    )
                    .await?;
                }
                Some(upstream_url) => match fetch_cleaned_online_m3u8(&client, &upstream_url).await {
                    Ok(playlist) => {
                        write_response(
                            &mut stream,
                            200,
                            "application/vnd.apple.mpegurl; charset=utf-8",
                            playlist.as_bytes(),
                            is_head,
                            keep_alive,
                            "no-cache",
                            None,
                        )
                        .await?;
                    }
                    Err(err) => {
                        write_response(
                            &mut stream,
                            502,
                            "text/plain",
                            err.as_bytes(),
                            is_head,
                            keep_alive,
                            "no-cache",
                            None,
                        )
                        .await?;
                    }
                },
            }
            if !keep_alive {
                return Ok(());
            }
            continue;
        }

        // Route 3: Scrubbing Preview Segment Index `/preview/index?mode=offline&id=...` or `?mode=online&url=...`
        if raw_target.starts_with("/preview/index") {
            let query = raw_target.split_once('?').map(|x| x.1).unwrap_or("");
            let mode = extract_query_param(query, "mode").unwrap_or_default();
            let result: Result<Vec<PreviewSegmentEntry>, String> = if mode == "offline" {
                let id = extract_query_param(query, "id").unwrap_or_default();
                if id.is_empty() || id.contains("..") || id.contains('/') || id.contains('\\') {
                    Err("Invalid offline id".to_string())
                } else {
                    let dl_dir = db.download_dir_for(&id);
                    let m3u8_path = dl_dir.join("index.m3u8");
                    match tokio::fs::read_to_string(&m3u8_path).await {
                        Ok(text) => Ok(build_preview_segments(&text, Some(&dl_dir))),
                        Err(e) => Err(format!("Cannot read offline m3u8: {}", e)),
                    }
                }
            } else {
                match extract_query_param(query, "url") {
                    Some(u) if !u.is_empty() => match fetch_cleaned_online_m3u8(&client, &u).await {
                        Ok(text) => Ok(build_preview_segments(&text, None)),
                        Err(e) => Err(e),
                    },
                    _ => Err("Missing url parameter".to_string()),
                }
            };

            match result {
                Ok(list) => {
                    let body = serde_json::to_vec(&list).unwrap_or_else(|_| b"[]".to_vec());
                    write_response(
                        &mut stream,
                        200,
                        "application/json; charset=utf-8",
                        &body,
                        is_head,
                        keep_alive,
                        "no-cache",
                        None,
                    )
                    .await?;
                }
                Err(err) => {
                    write_response(
                        &mut stream,
                        400,
                        "text/plain",
                        err.as_bytes(),
                        is_head,
                        keep_alive,
                        "no-cache",
                        None,
                    )
                    .await?;
                }
            }
            if !keep_alive {
                return Ok(());
            }
            continue;
        }

        // Route 4: Single-segment fetcher/cache for Online Hover Preview `/preview/fetch?url=<ts_url>`
        if raw_target.starts_with("/preview/fetch") {
            let query = raw_target.split_once('?').map(|x| x.1).unwrap_or("");
            match extract_query_param(query, "url") {
                Some(ts_url) if ts_url.starts_with("http://") || ts_url.starts_with("https://") => {
                    match fetch_and_cache_preview_segment(&client, &db.data_dir, &ts_url).await {
                        Ok(local_path) => {
                            let body = serde_json::json!({ "path": local_path }).to_string();
                            write_response(
                                &mut stream,
                                200,
                                "application/json; charset=utf-8",
                                body.as_bytes(),
                                is_head,
                                keep_alive,
                                "no-cache",
                                None,
                            )
                            .await?;
                        }
                        Err(err) => {
                            write_response(
                                &mut stream,
                                502,
                                "text/plain",
                                err.as_bytes(),
                                is_head,
                                keep_alive,
                                "no-cache",
                                None,
                            )
                            .await?;
                        }
                    }
                }
                _ => {
                    write_response(
                        &mut stream,
                        400,
                        "text/plain",
                        b"Missing or invalid ts url",
                        is_head,
                        keep_alive,
                        "no-cache",
                        None,
                    )
                    .await?;
                }
            }
            if !keep_alive {
                return Ok(());
            }
            continue;
        }

        // Route 2: Offline downloaded HLS files `/offline/<download_id>/<filename>`
        if let Some(rest) = raw_target.strip_prefix("/offline/") {
            let clean_rest = rest.split('?').next().unwrap_or("");
            let mut segs = clean_rest.splitn(2, '/');
            let download_id = segs.next().unwrap_or("");
            let filename = segs.next().unwrap_or("");

            // Strict path-traversal guard
            if download_id.is_empty()
                || filename.is_empty()
                || download_id.contains("..")
                || filename.contains("..")
                || filename.contains('/')
                || filename.contains('\\')
            {
                write_response(
                    &mut stream,
                    400,
                    "text/plain",
                    b"Invalid path",
                    is_head,
                    keep_alive,
                    "no-cache",
                    None,
                )
                .await?;
                if !keep_alive {
                    return Ok(());
                }
                continue;
            }

            let download_dir = db.download_dir_for(download_id);
            let file_path = download_dir.join(filename);
            match tokio::fs::read(&file_path).await {
                Ok(mut bytes) => {
                    let (content_type, cache_ctrl) = if filename.ends_with(".m3u8") {
                        // Sanitize & auto-repair offline M3U8 on the fly:
                        // 1. Normalize `#EXT-X-PLAYLIST-TYPE:vod` -> `VOD` & strip stray unencrypted `METHOD=NONE`
                        // 2. Scan local `.ts` headers for any PTS jump > 1.5s without `#EXT-X-DISCONTINUITY`
                        //    and inject `#EXT-X-DISCONTINUITY` (persisted once to disk -> instant Windows HLS seeks!)
                        if let Ok(text) = String::from_utf8(bytes.clone()) {
                            let (repaired, changed) =
                                repair_offline_m3u8_discontinuities(&download_dir, &text);
                            if changed {
                                let _ = tokio::fs::write(&file_path, repaired.as_bytes()).await;
                            }
                            bytes = repaired.into_bytes();
                        }
                        ("application/vnd.apple.mpegurl; charset=utf-8", "no-cache")
                    } else if filename.ends_with(".ts") {
                        ("video/mp2t", "public, max-age=3600")
                    } else if filename.ends_with(".jpg") || filename.ends_with(".jpeg") {
                        ("image/jpeg", "public, max-age=3600")
                    } else {
                        ("application/octet-stream", "public, max-age=3600")
                    };

                    if let Some(ref rh) = range_header {
                        if let Some((start, end)) = parse_byte_range(rh, bytes.len()) {
                            let slice = &bytes[start..=end];
                            let content_range = format!("bytes {}-{}/{}", start, end, bytes.len());
                            write_response(
                                &mut stream,
                                206,
                                content_type,
                                slice,
                                is_head,
                                keep_alive,
                                cache_ctrl,
                                Some(&content_range),
                            )
                            .await?;
                        } else {
                            write_response(
                                &mut stream,
                                416,
                                "text/plain",
                                b"Range Not Satisfiable",
                                is_head,
                                keep_alive,
                                "no-cache",
                                None,
                            )
                            .await?;
                        }
                    } else {
                        write_response(
                            &mut stream,
                            200,
                            content_type,
                            &bytes,
                            is_head,
                            keep_alive,
                            cache_ctrl,
                            None,
                        )
                        .await?;
                    }
                }
                Err(_) => {
                    write_response(
                        &mut stream,
                        404,
                        "text/plain",
                        b"Not Found",
                        is_head,
                        keep_alive,
                        "no-cache",
                        None,
                    )
                    .await?;
                }
            }
            if !keep_alive {
                return Ok(());
            }
            continue;
        }

        write_response(
            &mut stream,
            404,
            "text/plain",
            b"Not Found",
            is_head,
            keep_alive,
            "no-cache",
            None,
        )
        .await?;
        if !keep_alive {
            return Ok(());
        }
    }
}

fn find_header_end(buf: &[u8]) -> Option<usize> {
    buf.windows(4).position(|w| w == b"\r\n\r\n")
}

fn parse_byte_range(header: &str, total_len: usize) -> Option<(usize, usize)> {
    if total_len == 0 {
        return None;
    }
    let spec = header.strip_prefix("bytes=")?.split(',').next()?.trim();
    let (start_s, end_s) = spec.split_once('-')?;
    if start_s.is_empty() {
        // Suffix range: `bytes=-500`
        let suffix: usize = end_s.parse().ok()?;
        if suffix == 0 {
            return None;
        }
        let start = total_len.saturating_sub(suffix);
        return Some((start, total_len - 1));
    }
    let start: usize = start_s.parse().ok()?;
    if start >= total_len {
        return None;
    }
    let end = if end_s.is_empty() {
        total_len - 1
    } else {
        end_s.parse::<usize>().ok()?.min(total_len - 1)
    };
    if start > end {
        return None;
    }
    Some((start, end))
}

fn sanitize_served_m3u8(raw: &str) -> String {
    let mut out = String::with_capacity(raw.len());
    let mut encrypted = false;
    for line in raw.lines() {
        let trimmed = line.trim();
        if trimmed.eq_ignore_ascii_case("#EXT-X-PLAYLIST-TYPE:vod") {
            out.push_str("#EXT-X-PLAYLIST-TYPE:VOD\n");
            continue;
        }
        if trimmed.starts_with("#EXT-X-KEY:") {
            let is_none = trimmed.to_ascii_uppercase().contains("METHOD=NONE");
            if is_none && !encrypted {
                // Skip bogus redundant METHOD=NONE tag left over after stripping ad segments
                continue;
            }
            encrypted = !is_none;
        }
        out.push_str(line);
        out.push('\n');
    }
    out
}

/// Inspects an offline `index.m3u8` and its local `.ts` files to ensure any PTS jump > 1.5s
/// is explicitly marked with `#EXT-X-DISCONTINUITY` so Windows Media Foundation `AdaptiveMediaSource`
/// resets its presentation clock on seek instead of freezing video while waiting for drifted PTS!
fn repair_offline_m3u8_discontinuities(dir: &Path, raw: &str) -> (String, bool) {
    let sanitized = sanitize_served_m3u8(raw);
    // Already has discontinuity markers (either downloaded with updated filter or previously repaired)
    if sanitized.contains("#EXT-X-DISCONTINUITY") {
        let changed = sanitized != raw;
        return (sanitized, changed);
    }

    let lines: Vec<&str> = sanitized.lines().collect();
    let mut out = String::with_capacity(sanitized.len() + 256);
    let mut playlist_time: f64 = 0.0;
    let mut prev_drift: Option<f64> = None;
    let mut injected_any = false;

    let mut i = 0;
    while i < lines.len() {
        let trimmed = lines[i].trim();
        if let Some(rest) = trimmed.strip_prefix("#EXTINF:") {
            let dur: f64 = rest
                .split(',')
                .next()
                .and_then(|s| s.trim().parse().ok())
                .unwrap_or(0.0);

            // Look ahead for the segment filename line right after `#EXTINF:`
            let seg_line_idx = i + 1;
            if seg_line_idx < lines.len() {
                let seg_name = lines[seg_line_idx].trim();
                if !seg_name.is_empty() && !seg_name.starts_with('#') && seg_name.ends_with(".ts") {
                    if let Some(video_pts) = read_first_video_pts_sec(&dir.join(seg_name)) {
                        let drift = video_pts - playlist_time;
                        if let Some(prev) = prev_drift {
                            if (drift - prev).abs() > 1.5 {
                                out.push_str("#EXT-X-DISCONTINUITY\n");
                                injected_any = true;
                            }
                        }
                        prev_drift = Some(drift);
                    }
                    playlist_time += dur;
                    out.push_str(lines[i]);
                    out.push('\n');
                    out.push_str(lines[seg_line_idx]);
                    out.push('\n');
                    i += 2;
                    continue;
                }
            }
        }
        out.push_str(lines[i]);
        out.push('\n');
        i += 1;
    }

    let changed = injected_any || out != raw;
    (out, changed)
}

/// Reads only the first 16 KB of a local MPEG-TS segment to extract the first video PES PTS (in seconds).
fn read_first_video_pts_sec(path: &Path) -> Option<f64> {
    let mut file = std::fs::File::open(path).ok()?;
    let mut buf = [0u8; 16384];
    let n = file.read(&mut buf).ok()?;
    let data = &buf[..n];

    let mut p = 0;
    while p + 188 <= data.len() {
        if data[p] != 0x47 {
            p += 1;
            continue;
        }
        let pusi = (data[p + 1] & 0x40) != 0;
        if pusi {
            let afc = (data[p + 3] >> 4) & 0x03;
            let mut off = p + 4;
            if afc == 3 && off < p + 188 {
                off += 1 + data[off] as usize;
            }
            if afc == 1 || afc == 3 {
                if off + 14 <= p + 188
                    && data[off] == 0x00
                    && data[off + 1] == 0x00
                    && data[off + 2] == 0x01
                {
                    let stream_id = data[off + 3];
                    // Video stream PES (`0xE0..=0xEF`)
                    if (0xE0..=0xEF).contains(&stream_id) {
                        let pts_dts_flags = (data[off + 7] >> 6) & 0x03;
                        if pts_dts_flags >= 2 {
                            let i = off + 9;
                            let pts: u64 = (((data[i] & 0x0E) as u64) << 29)
                                | ((data[i + 1] as u64) << 22)
                                | (((data[i + 2] & 0xFE) as u64) << 14)
                                | ((data[i + 3] as u64) << 7)
                                | ((data[i + 4] as u64) >> 1);
                            return Some(pts as f64 / 90_000.0);
                        }
                    }
                }
            }
        }
        p += 188;
    }
    None
}

#[allow(clippy::too_many_arguments)]
async fn write_response(
    stream: &mut TcpStream,
    status: u16,
    content_type: &str,
    body: &[u8],
    head_only: bool,
    keep_alive: bool,
    cache_control: &str,
    content_range: Option<&str>,
) -> Result<(), std::io::Error> {
    let reason = match status {
        200 => "OK",
        206 => "Partial Content",
        400 => "Bad Request",
        404 => "Not Found",
        405 => "Method Not Allowed",
        416 => "Range Not Satisfiable",
        _ => "Bad Gateway",
    };
    let conn_hdr = if keep_alive {
        "keep-alive\r\nKeep-Alive: timeout=15, max=1000"
    } else {
        "close"
    };
    let range_line = match content_range {
        Some(cr) => format!("Content-Range: {}\r\n", cr),
        None => String::new(),
    };
    let header = format!(
        "HTTP/1.1 {} {}\r\nContent-Type: {}\r\nContent-Length: {}\r\nAccept-Ranges: bytes\r\n{}Access-Control-Allow-Origin: *\r\nCache-Control: {}\r\nConnection: {}\r\n\r\n",
        status,
        reason,
        content_type,
        body.len(),
        range_line,
        cache_control,
        conn_hdr
    );
    stream.write_all(header.as_bytes()).await?;
    if !head_only && !body.is_empty() {
        stream.write_all(body).await?;
    }
    stream.flush().await?;
    Ok(())
}

fn extract_query_param(query: &str, key: &str) -> Option<String> {
    for pair in query.split('&') {
        if let Some((k, v)) = pair.split_once('=') {
            if k == key {
                return urlencoding::decode(v).ok().map(|s| s.into_owned());
            }
        }
    }
    None
}

async fn fetch_cleaned_online_m3u8(client: &Client, initial_url: &str) -> Result<String, String> {
    let mut current_url = initial_url.to_string();
    for _depth in 0..4 {
        let resp = client
            .get(&current_url)
            .send()
            .await
            .map_err(|e| format!("Upstream M3U8 fetch failed: {}", e))?;
        if !resp.status().is_success() {
            return Err(format!("Upstream returned HTTP {}", resp.status()));
        }
        let final_url = resp.url().to_string();
        let text = resp
            .text()
            .await
            .map_err(|e| format!("Failed reading upstream M3U8: {}", e))?;

        if let Some(variant) = pick_best_variant_url(&text, &final_url) {
            current_url = variant;
            continue;
        }

        let cleaned = parse_and_clean_media_playlist(&text, &final_url);
        let rendered = render_media_playlist(
            &cleaned,
            |_idx, seg| seg.url.clone(),
            |key_line| key_line.to_string(),
        );
        return Ok(sanitize_served_m3u8(&rendered));
    }
    Err("Too many M3U8 master playlist redirects".to_string())
}

fn build_preview_segments(m3u8_text: &str, offline_dir: Option<&Path>) -> Vec<PreviewSegmentEntry> {
    let mut entries = Vec::new();
    let mut t: f64 = 0.0;
    let mut pending_dur: Option<f64> = None;

    for raw_line in m3u8_text.lines() {
        let line = raw_line.trim();
        if line.is_empty() {
            continue;
        }
        if let Some(rest) = line.strip_prefix("#EXTINF:") {
            let dur: f64 = rest
                .split(',')
                .next()
                .and_then(|s| s.trim().parse().ok())
                .unwrap_or(4.0);
            pending_dur = Some(dur.max(0.1));
            continue;
        }
        if line.starts_with('#') {
            continue;
        }
        let dur = pending_dur.take().unwrap_or(4.0);
        let start = t;
        let end = t + dur;
        t = end;

        let idx = entries.len();
        if let Some(dir) = offline_dir {
            entries.push(PreviewSegmentEntry {
                idx,
                start,
                end,
                path: Some(dir.join(line).to_string_lossy().to_string()),
                url: None,
            });
        } else {
            entries.push(PreviewSegmentEntry {
                idx,
                start,
                end,
                path: None,
                url: Some(line.to_string()),
            });
        }
    }
    entries
}

fn fnv1a_hex(s: &str) -> String {
    let mut hash: u64 = 0xcbf29ce484222325;
    for b in s.as_bytes() {
        hash ^= *b as u64;
        hash = hash.wrapping_mul(0x100000001b3);
    }
    format!("{:016x}", hash)
}

async fn fetch_and_cache_preview_segment(
    client: &Client,
    data_dir: &Path,
    ts_url: &str,
) -> Result<String, String> {
    let cache_dir = data_dir.join("preview_cache");
    let _ = tokio::fs::create_dir_all(&cache_dir).await;

    let file_path = cache_dir.join(format!("{}.ts", fnv1a_hex(ts_url)));
    if let Ok(meta) = tokio::fs::metadata(&file_path).await {
        if meta.len() > 188 {
            return Ok(file_path.to_string_lossy().to_string());
        }
    }

    let resp = tokio::time::timeout(Duration::from_secs(5), client.get(ts_url).send())
        .await
        .map_err(|_| "Timeout downloading preview segment".to_string())?
        .map_err(|e| format!("Preview download error: {}", e))?;

    if !resp.status().is_success() {
        return Err(format!("Preview HTTP {}", resp.status()));
    }

    let bytes = tokio::time::timeout(Duration::from_secs(5), resp.bytes())
        .await
        .map_err(|_| "Timeout reading preview bytes".to_string())?
        .map_err(|e| format!("Preview bytes error: {}", e))?;

    if bytes.len() < 188 {
        return Err("Empty TS segment".to_string());
    }

    let tmp_path = file_path.with_extension("ts.part");
    tokio::fs::write(&tmp_path, &bytes)
        .await
        .map_err(|e| format!("Write preview cache error: {}", e))?;
    let _ = tokio::fs::rename(&tmp_path, &file_path).await;

    // Lightweight cache pruning: keep at most 32 recent preview segments (~25-35 MB max)
    if let Ok(entries) = std::fs::read_dir(&cache_dir) {
        let mut files: Vec<(std::time::SystemTime, std::path::PathBuf)> = entries
            .filter_map(|e| e.ok())
            .filter_map(|e| {
                let p = e.path();
                if p.extension().and_then(|x| x.to_str()) != Some("ts") {
                    return None;
                }
                let m = e.metadata().ok()?.modified().ok()?;
                Some((m, p))
            })
            .collect();
        if files.len() > 32 {
            files.sort_by_key(|(t, _)| *t);
            for (_, old_p) in files.iter().take(files.len() - 28) {
                let _ = std::fs::remove_file(old_p);
            }
        }
    }

    Ok(file_path.to_string_lossy().to_string())
}
