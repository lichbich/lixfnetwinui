use regex::Regex;
use std::sync::OnceLock;
use url::Url;

/// Resolve a relative or absolute URI against a playlist base URL.
pub fn resolve_uri(base_url: &str, candidate: &str) -> String {
    let trimmed = candidate.trim();
    if trimmed.starts_with("http://") || trimmed.starts_with("https://") {
        return trimmed.to_string();
    }
    if let Ok(base) = Url::parse(base_url) {
        if let Ok(joined) = base.join(trimmed) {
            return joined.to_string();
        }
    }
    trimmed.to_string()
}

/// Detect whether an M3U8 playlist is a Master Playlist (contains `#EXT-X-STREAM-INF`).
/// If so, returns the highest-bandwidth variant playlist URL.
pub fn pick_best_variant_url(master_playlist: &str, base_url: &str) -> Option<String> {
    if !master_playlist.contains("#EXT-X-STREAM-INF") {
        return None;
    }

    let mut best_bw: u64 = 0;
    let mut best_url: Option<String> = None;
    let mut pending_bw: Option<u64> = None;

    for raw_line in master_playlist.lines() {
        let line = raw_line.trim();
        if line.is_empty() {
            continue;
        }
        if line.starts_with("#EXT-X-STREAM-INF") {
            let bw = extract_bandwidth(line).unwrap_or(1);
            pending_bw = Some(bw);
        } else if !line.starts_with('#') {
            if let Some(bw) = pending_bw.take() {
                let resolved = resolve_uri(base_url, line);
                if bw >= best_bw || best_url.is_none() {
                    best_bw = bw;
                    best_url = Some(resolved);
                }
            }
        }
    }

    best_url
}

fn extract_bandwidth(line: &str) -> Option<u64> {
    let upper = line.to_uppercase();
    let idx = upper.find("BANDWIDTH=")?;
    let rest = &line[idx + "BANDWIDTH=".len()..];
    let digits: String = rest.chars().take_while(|c| c.is_ascii_digit()).collect();
    digits.parse::<u64>().ok()
}

/// Exact port of web `lixfnet/lib/m3u8Filter.ts`:
/// Strips ONLY standalone stitched commercial ad clips (e.g. `/v9/<32-hex-md5>/segment_0001.ts`
/// or gambling brand domains) while PRESERVING genuine movie segments (including `convertv7`/`convertv8`/`convertv9`
/// re-encoded movie scenes) AND preserving `#EXT-X-DISCONTINUITY` tags so Windows Media Foundation
/// keeps 100% accurate video/audio PTS sync across seeks!
const AD_SIGNATURES: &[&str] = &[
    "d61a03b1dabe537cc05ffe5c9c280f56",
    "9922.com",
    "f8bet",
    "jun88",
    "hi88",
    "shbet",
    "new88",
    "789bet",
    "okvip",
    "bet88",
    "fb88",
    "bk8",
    "w88",
    "dafabet",
    "m88",
    "fun88",
    "188bet",
    "kubet",
    "thabet",
    "78win",
    "mb66",
    "79king",
    "ku11",
    "/adjump/",
    "quangcao",
];

fn ad_clip_regex() -> &'static Regex {
    static RE: OnceLock<Regex> = OnceLock::new();
    RE.get_or_init(|| {
        Regex::new(r"(?i)(?:^|/|%2F)[a-f0-9]{32}(?:/|%2F)segment_\d+\.ts").unwrap()
    })
}

pub fn is_ad_pattern(text: &str) -> bool {
    if ad_clip_regex().is_match(text) {
        return true;
    }
    let decoded = urlencoding::decode(text)
        .map(|s| s.into_owned())
        .unwrap_or_else(|_| text.to_string());
    if ad_clip_regex().is_match(&decoded) {
        return true;
    }
    let lower = decoded.to_ascii_lowercase();
    AD_SIGNATURES.iter().any(|sig| lower.contains(sig))
}

#[derive(Debug, Clone)]
pub struct CleanedMediaPlaylist {
    pub header_lines: Vec<String>,
    pub segments: Vec<MediaSegment>,
    pub has_endlist: bool,
}

#[derive(Debug, Clone)]
pub struct MediaSegment {
    pub extinf: String,
    pub key_line: Option<String>,
    pub discontinuity_before: bool,
    pub url: String,
}

/// Parses a media M3U8 playlist, strips ONLY stitched commercial ad blocks matching `is_ad_pattern`
/// (exact same logic as web `m3u8Filter.ts`), preserves genuine movie `convertv*` scenes,
/// and preserves `#EXT-X-DISCONTINUITY` tags for instant, zero-freeze Windows HLS seeking!
pub fn parse_and_clean_media_playlist(raw_m3u8: &str, base_url: &str) -> CleanedMediaPlaylist {
    let mut header_lines: Vec<String> = Vec::new();
    let mut raw_blocks: Vec<(bool, Vec<MediaSegment>)> = vec![(false, Vec::new())];
    let mut current_key_line: Option<String> = None;
    let mut pending_extinf: Option<String> = None;
    let mut seen_first_segment = false;
    let mut has_endlist = false;

    for raw_line in raw_m3u8.lines() {
        let line = raw_line.trim();
        if line.is_empty() {
            continue;
        }

        if line == "#EXT-X-ENDLIST" {
            has_endlist = true;
            continue;
        }

        if line.starts_with("#EXT-X-DISCONTINUITY") {
            if !raw_blocks.last().map(|(_, b)| b.is_empty()).unwrap_or(true) {
                raw_blocks.push((true, Vec::new()));
            } else if let Some(last) = raw_blocks.last_mut() {
                if seen_first_segment {
                    last.0 = true;
                }
            }
            continue;
        }

        if line.starts_with("#EXT-X-KEY") {
            let rewritten = rewrite_key_uri(line, base_url);
            current_key_line = Some(rewritten);
            continue;
        }

        if line.starts_with("#EXTINF:") {
            seen_first_segment = true;
            pending_extinf = Some(line.to_string());
            continue;
        }

        if line.starts_with('#') {
            if !seen_first_segment {
                if line.eq_ignore_ascii_case("#EXT-X-PLAYLIST-TYPE:vod") {
                    header_lines.push("#EXT-X-PLAYLIST-TYPE:VOD".to_string());
                } else {
                    header_lines.push(line.to_string());
                }
            }
            continue;
        }

        // Media segment URI
        let abs_url = resolve_uri(base_url, line);
        let extinf = pending_extinf
            .take()
            .unwrap_or_else(|| "#EXTINF:4.0,".to_string());

        if let Some((_, block)) = raw_blocks.last_mut() {
            block.push(MediaSegment {
                extinf,
                key_line: current_key_line.clone(),
                discontinuity_before: false,
                url: abs_url,
            });
        }
    }

    let total_segs: usize = raw_blocks.iter().map(|(_, b)| b.len()).sum();
    let mut clean_segments: Vec<MediaSegment> = Vec::with_capacity(total_segs);
    let mut need_discontinuity = false;

    for (had_disc_before, block) in raw_blocks {
        if block.is_empty() {
            if had_disc_before && !clean_segments.is_empty() {
                need_discontinuity = true;
            }
            continue;
        }

        // Strip block ONLY if it actually contains known ad segments (e.g. /<32-hex>/segment_XXXX.ts)
        let block_is_ad = block.iter().any(|s| is_ad_pattern(&s.url));
        if block_is_ad {
            if !clean_segments.is_empty() {
                // Keep a single discontinuity marker where the ad block was removed for clean PTS sync!
                need_discontinuity = true;
            }
            continue;
        }

        if had_disc_before && !clean_segments.is_empty() {
            need_discontinuity = true;
        }

        for mut seg in block {
            if is_ad_pattern(&seg.url) {
                if !clean_segments.is_empty() {
                    need_discontinuity = true;
                }
                continue;
            }
            seg.discontinuity_before = need_discontinuity && !clean_segments.is_empty();
            need_discontinuity = false;
            clean_segments.push(seg);
        }
    }

    if header_lines.is_empty() {
        header_lines.push("#EXTM3U".to_string());
        header_lines.push("#EXT-X-VERSION:3".to_string());
        header_lines.push("#EXT-X-PLAYLIST-TYPE:VOD".to_string());
        header_lines.push("#EXT-X-TARGETDURATION:10".to_string());
        header_lines.push("#EXT-X-MEDIA-SEQUENCE:0".to_string());
    }

    CleanedMediaPlaylist {
        header_lines,
        segments: clean_segments,
        has_endlist,
    }
}

fn rewrite_key_uri(line: &str, base_url: &str) -> String {
    if let Some(start) = line.find("URI=\"") {
        let after = &line[start + 5..];
        if let Some(end) = after.find('"') {
            let raw_uri = &after[..end];
            let abs = resolve_uri(base_url, raw_uri);
            let mut out = String::new();
            out.push_str(&line[..start + 5]);
            out.push_str(&abs);
            out.push_str(&after[end..]);
            return out;
        }
    }
    line.to_string()
}

/// Serialize cleaned media playlist back to M3U8 text (for online proxy or offline local index.m3u8).
pub fn render_media_playlist(
    cleaned: &CleanedMediaPlaylist,
    map_segment_url: impl Fn(usize, &MediaSegment) -> String,
    map_key_line: impl Fn(&str) -> String,
) -> String {
    let mut out = String::with_capacity(cleaned.segments.len() * 88 + 256);
    for h in &cleaned.header_lines {
        if h.eq_ignore_ascii_case("#EXT-X-PLAYLIST-TYPE:vod") {
            out.push_str("#EXT-X-PLAYLIST-TYPE:VOD\n");
        } else {
            out.push_str(h);
            out.push('\n');
        }
    }

    let mut last_key: Option<String> = None;
    let mut encrypted = false;
    for (idx, seg) in cleaned.segments.iter().enumerate() {
        if seg.discontinuity_before && idx > 0 {
            out.push_str("#EXT-X-DISCONTINUITY\n");
        }
        if let Some(ref k) = seg.key_line {
            let is_none = k.to_ascii_uppercase().contains("METHOD=NONE");
            if is_none && !encrypted {
                // Skip bogus METHOD=NONE when no encryption key was ever active
            } else if last_key.as_deref() != Some(k.as_str()) {
                out.push_str(&map_key_line(k));
                out.push('\n');
                last_key = Some(k.clone());
                encrypted = !is_none;
            }
        }
        out.push_str(&seg.extinf);
        out.push('\n');
        out.push_str(&map_segment_url(idx, seg));
        out.push('\n');
    }

    if cleaned.has_endlist || !cleaned.segments.is_empty() {
        out.push_str("#EXT-X-ENDLIST\n");
    }
    out
}
