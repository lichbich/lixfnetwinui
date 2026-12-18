use crate::models::{HomeCatalogResponse, HomeRowData, MovieCard, WatchProgressRecord};
use crate::phimapi::{
    fetch_list_with_options, fetch_tmdb_artwork, search_movies_raw, PHIMAPI_BASE, TMDB_API_KEY,
};
use reqwest::Client;
use serde_json::Value;
use std::collections::{HashMap, HashSet};
use std::sync::{Mutex, OnceLock};
use std::time::{Instant, SystemTime, UNIX_EPOCH};
use tokio::sync::Semaphore;

struct CachedSets {
    china_slugs: HashSet<String>,
    thai_filter_set: HashSet<String>,
    fetched_at: Instant,
}

struct CachedTop10 {
    netflix_series: Vec<MovieCard>,
    netflix_films: Vec<MovieCard>,
    apple_tv: Vec<MovieCard>,
    hbo_max: Vec<MovieCard>,
    disney_plus: Vec<MovieCard>,
    fetched_at: Instant,
}

fn filter_sets_cache() -> &'static Mutex<Option<CachedSets>> {
    static CELL: OnceLock<Mutex<Option<CachedSets>>> = OnceLock::new();
    CELL.get_or_init(|| Mutex::new(None))
}

fn top10_cache() -> &'static Mutex<Option<CachedTop10>> {
    static CELL: OnceLock<Mutex<Option<CachedTop10>>> = OnceLock::new();
    CELL.get_or_init(|| Mutex::new(None))
}

pub fn current_year() -> i32 {
    let secs = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_secs())
        .unwrap_or(1_770_000_000);
    // Approximate Gregorian year (exact enough for current release year checks)
    1970 + (secs / 31_556_952) as i32
}

/// Normalize Vietnamese text (lowercase, strip common diacritics) for reliable matching.
pub fn normalize_vn(input: &str) -> String {
    let mut out = String::with_capacity(input.len());
    for ch in input.to_lowercase().chars() {
        let mapped = match ch {
            'à' | 'á' | 'ạ' | 'ả' | 'ã' | 'â' | 'ầ' | 'ấ' | 'ậ' | 'ẩ' | 'ẫ' | 'ă' | 'ằ' | 'ắ'
            | 'ặ' | 'ẳ' | 'ẵ' => 'a',
            'è' | 'é' | 'ẹ' | 'ẻ' | 'ẽ' | 'ê' | 'ề' | 'ế' | 'ệ' | 'ể' | 'ễ' => 'e',
            'ì' | 'í' | 'ị' | 'ỉ' | 'ĩ' => 'i',
            'ò' | 'ó' | 'ọ' | 'ỏ' | 'õ' | 'ô' | 'ồ' | 'ố' | 'ộ' | 'ổ' | 'ỗ' | 'ơ' | 'ờ' | 'ớ'
            | 'ợ' | 'ở' | 'ỡ' => 'o',
            'ù' | 'ú' | 'ụ' | 'ủ' | 'ũ' | 'ư' | 'ừ' | 'ứ' | 'ự' | 'ử' | 'ữ' => 'u',
            'ỳ' | 'ý' | 'ỵ' | 'ỷ' | 'ỹ' => 'y',
            'đ' => 'd',
            c if c.is_ascii_alphanumeric() => c,
            _ => ' ',
        };
        out.push(mapped);
    }
    out.split_whitespace().collect::<Vec<_>>().join(" ")
}

/// Exact web rule (`resolveMovieBadges` in `movieApi.ts`):
/// - Never badge Trailer / Sắp chiếu
/// - "TẬP MỚI": ONLY ongoing series (`year == 0 || year >= currentYear - 1`, status has "Tập" and NOT completed!)
/// - "PHIM MỚI": ONLY `is_new_added` (top 8 of page 1) AND `year >= currentYear` AND (movie OR completed series)
pub fn resolve_movie_ribbon(
    is_series: bool,
    year: i32,
    episode_current: &str,
    is_new_added: bool,
) -> Option<String> {
    let ep_norm = normalize_vn(episode_current);
    if ep_norm.contains("trailer")
        || ep_norm.contains("sap chieu")
        || ep_norm.contains("nha hang")
    {
        return None;
    }

    let cy = current_year();
    let is_current_year = year >= cy;
    let is_ongoing_year = year == 0 || year >= cy - 1;

    let is_completed = is_completed_status(&ep_norm);
    let is_ongoing = !is_completed
        && (ep_norm.contains("tap") || ep_norm.contains("ep"))
        && !ep_norm.is_empty();

    if is_series && is_ongoing_year && is_ongoing {
        return Some("TẬP MỚI".to_string());
    }
    if is_new_added && is_current_year && (!is_series || is_completed) {
        return Some("PHIM MỚI".to_string());
    }
    None
}

fn is_completed_status(ep_norm: &str) -> bool {
    if ep_norm.contains("hoan tat")
        || ep_norm.contains("tron bo")
        || ep_norm.contains("full")
        || ep_norm.ends_with("end")
        || ep_norm.contains(" end")
    {
        return true;
    }
    // Check `X/X` pattern like `16/16`
    for tok in ep_norm.split_whitespace() {
        if let Some((a, b)) = tok.split_once('/') {
            if let (Ok(na), Ok(nb)) = (a.parse::<u32>(), b.parse::<u32>()) {
                if nb > 0 && na >= nb {
                    return true;
                }
            }
        }
    }
    false
}

/// Rule 1: Multi-layer Chinese content block (exact port of `isChineseMovie` in web `movieApi.ts`)
pub fn is_chinese_movie(movie: &MovieCard, china_slugs: &HashSet<String>) -> bool {
    if !movie.slug.is_empty() && china_slugs.contains(&movie.slug) {
        return true;
    }
    if movie.country_slug == "trung-quoc" {
        return true;
    }
    let country_n = normalize_vn(&movie.country);
    if country_n.contains("trung") || country_n.contains("china") {
        return true;
    }
    let lang_n = normalize_vn(&movie.lang);
    if lang_n.contains("trung")
        || lang_n.contains("quang")
        || lang_n.contains("quan thoai")
        || lang_n.contains("mandarin")
    {
        return true;
    }

    // Has CJK Hanzi without Japanese Kana
    let combined = format!("{} {}", movie.title, movie.sub_title);
    let has_cjk = combined.chars().any(|c| ('\u{4E00}'..='\u{9FA5}').contains(&c));
    let has_kana = combined.chars().any(|c| ('\u{3040}'..='\u{30FF}').contains(&c));
    if has_cjk && !has_kana {
        return true;
    }

    let text_n = normalize_vn(&combined);
    const CHINESE_KEYWORDS: &[&str] = &[
        "trung quoc",
        "trung hoa",
        "bac kinh",
        "thuong hai",
        "tu cam thanh",
        "dai luc",
        "tu tien",
        "tien hiep",
        "kiem hiep",
        "huyen huyen",
        "dan duoc",
        "tong mon",
        "dau khi",
        "dau la dai luc",
        "dau pha thuong khung",
        "donghua",
        "hoang cung",
        "cung dau",
        "thai giam",
        "hoang de",
        "cam y ve",
    ];
    if !has_kana && !country_n.contains("nhat") && !country_n.contains("han") && !country_n.contains("viet") {
        if CHINESE_KEYWORDS.iter().any(|kw| text_n.contains(kw)) {
            return true;
        }
    }
    false
}

fn is_horror_text(s: &str) -> bool {
    let n = normalize_vn(s);
    const TOKENS: &[&str] = &[
        "kinh di",
        "giat gan",
        "gay can",
        "horror",
        "thriller",
        "slasher",
    ];
    TOKENS.iter().any(|t| n.contains(t))
}

pub fn is_horror_or_thriller(movie: &MovieCard) -> bool {
    movie.genres.iter().any(|g| is_horror_text(g))
}

fn is_thai_origin(movie: &MovieCard) -> bool {
    if movie.country_slug == "thai-lan" {
        return true;
    }
    let cn = normalize_vn(&movie.country);
    if cn.contains("thai lan") || cn == "thai" || cn.contains("thailand") {
        return true;
    }
    let ln = normalize_vn(&movie.lang);
    if ln.contains("tieng thai") || ln.contains("thai lan") {
        return true;
    }
    let combined = format!("{} {}", movie.title, movie.sub_title);
    if combined.chars().any(|c| ('\u{0E00}'..='\u{0E7F}').contains(&c)) {
        return true;
    }
    false
}

/// Rule 2: Hide non-horror Thai content while ALWAYS preserving Thai Horror / Thriller!
pub fn is_disallowed_thai_movie(movie: &MovieCard, thai_filter_set: &HashSet<String>) -> bool {
    if is_horror_or_thriller(movie) {
        return false;
    }
    let t1 = normalize_vn(&movie.title);
    let t2 = normalize_vn(&movie.sub_title);

    if (!movie.slug.is_empty() && thai_filter_set.contains(&format!("allow:{}", movie.slug)))
        || (!t1.is_empty() && thai_filter_set.contains(&format!("allowtitle:{}", t1)))
        || (!t2.is_empty() && thai_filter_set.contains(&format!("allowtitle:{}", t2)))
    {
        return false;
    }

    if !movie.slug.is_empty() && thai_filter_set.contains(&movie.slug) {
        return true;
    }
    if is_thai_origin(movie) {
        return true;
    }

    let has_explicit_non_thai =
        !movie.country_slug.is_empty() && movie.country_slug != "thai-lan";
    if !has_explicit_non_thai {
        if (!t1.is_empty() && thai_filter_set.contains(&format!("title:{}", t1)))
            || (!t2.is_empty() && thai_filter_set.contains(&format!("title:{}", t2)))
        {
            return true;
        }
    }
    false
}

pub async fn get_filter_sets(client: &Client) -> (HashSet<String>, HashSet<String>) {
    if let Ok(guard) = filter_sets_cache().lock() {
        if let Some(ref c) = *guard {
            if c.fetched_at.elapsed().as_secs() < 600 {
                return (c.china_slugs.clone(), c.thai_filter_set.clone());
            }
        }
    }

    // Fetch 6 pages of China slugs + 2 pages of Thai Horror + 4 pages of all Thai movies in parallel
    let (c1, c2, c3, c4, c5, c6, th1, th2, ta1, ta2, ta3, ta4) = tokio::join!(
        fetch_raw_items(client, format!("{}/v1/api/quoc-gia/trung-quoc?page=1&limit=40", PHIMAPI_BASE)),
        fetch_raw_items(client, format!("{}/v1/api/quoc-gia/trung-quoc?page=2&limit=40", PHIMAPI_BASE)),
        fetch_raw_items(client, format!("{}/v1/api/quoc-gia/trung-quoc?page=3&limit=40", PHIMAPI_BASE)),
        fetch_raw_items(client, format!("{}/v1/api/quoc-gia/trung-quoc?page=4&limit=40", PHIMAPI_BASE)),
        fetch_raw_items(client, format!("{}/v1/api/quoc-gia/trung-quoc?page=5&limit=40", PHIMAPI_BASE)),
        fetch_raw_items(client, format!("{}/v1/api/quoc-gia/trung-quoc?page=6&limit=40", PHIMAPI_BASE)),
        fetch_raw_items(client, format!("{}/v1/api/quoc-gia/thai-lan?category=kinh-di&limit=64&page=1", PHIMAPI_BASE)),
        fetch_raw_items(client, format!("{}/v1/api/quoc-gia/thai-lan?category=kinh-di&limit=64&page=2", PHIMAPI_BASE)),
        fetch_raw_items(client, format!("{}/v1/api/quoc-gia/thai-lan?limit=64&page=1", PHIMAPI_BASE)),
        fetch_raw_items(client, format!("{}/v1/api/quoc-gia/thai-lan?limit=64&page=2", PHIMAPI_BASE)),
        fetch_raw_items(client, format!("{}/v1/api/quoc-gia/thai-lan?limit=64&page=3", PHIMAPI_BASE)),
        fetch_raw_items(client, format!("{}/v1/api/quoc-gia/thai-lan?limit=64&page=4", PHIMAPI_BASE)),
    );

    let mut china_slugs = HashSet::new();
    for page in [c1, c2, c3, c4, c5, c6] {
        for item in page {
            if let Some(s) = item.get("slug").and_then(|x| x.as_str()) {
                china_slugs.insert(s.to_string());
            }
        }
    }

    let mut thai_filter_set = HashSet::new();
    let mut allowed_slugs = HashSet::new();
    let mut allowed_titles = HashSet::new();

    for page in [th1, th2] {
        for item in page {
            if let Some(s) = item.get("slug").and_then(|x| x.as_str()) {
                allowed_slugs.insert(s.to_string());
                thai_filter_set.insert(format!("allow:{}", s));
            }
            if let Some(n) = item.get("name").and_then(|x| x.as_str()) {
                let tn = normalize_vn(n);
                if !tn.is_empty() {
                    allowed_titles.insert(tn.clone());
                    thai_filter_set.insert(format!("allowtitle:{}", tn));
                }
            }
            if let Some(n) = item.get("origin_name").and_then(|x| x.as_str()) {
                let tn = normalize_vn(n);
                if !tn.is_empty() {
                    allowed_titles.insert(tn.clone());
                    thai_filter_set.insert(format!("allowtitle:{}", tn));
                }
            }
        }
    }

    for page in [ta1, ta2, ta3, ta4] {
        for item in page {
            let has_horror_cat = item
                .get("category")
                .and_then(|c| c.as_array())
                .map(|arr| {
                    arr.iter().any(|g| {
                        g.get("slug").and_then(|x| x.as_str()) == Some("kinh-di")
                            || g.get("name")
                                .and_then(|x| x.as_str())
                                .map(is_horror_text)
                                .unwrap_or(false)
                    })
                })
                .unwrap_or(false);

            let slug = item.get("slug").and_then(|x| x.as_str()).unwrap_or("");
            let t1 = item
                .get("name")
                .and_then(|x| x.as_str())
                .map(normalize_vn)
                .unwrap_or_default();
            let t2 = item
                .get("origin_name")
                .and_then(|x| x.as_str())
                .map(normalize_vn)
                .unwrap_or_default();

            if has_horror_cat {
                if !slug.is_empty() {
                    allowed_slugs.insert(slug.to_string());
                    thai_filter_set.insert(format!("allow:{}", slug));
                }
                if !t1.is_empty() {
                    allowed_titles.insert(t1.clone());
                    thai_filter_set.insert(format!("allowtitle:{}", t1));
                }
                if !t2.is_empty() {
                    allowed_titles.insert(t2.clone());
                    thai_filter_set.insert(format!("allowtitle:{}", t2));
                }
                continue;
            }

            if (!slug.is_empty() && allowed_slugs.contains(slug))
                || (!t1.is_empty() && allowed_titles.contains(&t1))
                || (!t2.is_empty() && allowed_titles.contains(&t2))
            {
                continue;
            }
            if !slug.is_empty() {
                thai_filter_set.insert(slug.to_string());
            }
            if !t1.is_empty() {
                thai_filter_set.insert(format!("title:{}", t1));
            }
            if !t2.is_empty() {
                thai_filter_set.insert(format!("title:{}", t2));
            }
        }
    }

    if let Ok(mut guard) = filter_sets_cache().lock() {
        *guard = Some(CachedSets {
            china_slugs: china_slugs.clone(),
            thai_filter_set: thai_filter_set.clone(),
            fetched_at: Instant::now(),
        });
    }

    (china_slugs, thai_filter_set)
}

async fn fetch_raw_items(client: &Client, url: String) -> Vec<Value> {
    let resp = match client.get(&url).send().await {
        Ok(r) if r.status().is_success() => r,
        _ => return Vec::new(),
    };
    let json: Value = match resp.json().await {
        Ok(v) => v,
        Err(_) => return Vec::new(),
    };
    json.get("items")
        .and_then(|x| x.as_array())
        .or_else(|| json.get("data").and_then(|d| d.get("items")).and_then(|x| x.as_array()))
        .cloned()
        .unwrap_or_default()
}

fn filter_clean_list(
    list: Vec<MovieCard>,
    china_slugs: &HashSet<String>,
    thai_filter_set: &HashSet<String>,
    limit: usize,
) -> Vec<MovieCard> {
    let mut seen = HashSet::new();
    let mut out = Vec::with_capacity(list.len().min(limit));
    for m in list {
        let key = if !m.slug.is_empty() { m.slug.clone() } else { m.id.clone() };
        if !seen.insert(key) {
            continue;
        }
        if is_chinese_movie(&m, china_slugs) || is_disallowed_thai_movie(&m, thai_filter_set) {
            continue;
        }
        out.push(m);
        if out.len() >= limit {
            break;
        }
    }
    out
}

fn exclude_hero(list: Vec<MovieCard>, hero: Option<&MovieCard>) -> Vec<MovieCard> {
    let Some(h) = hero else {
        return list;
    };
    list.into_iter()
        .filter(|m| m.slug != h.slug && m.id != h.id)
        .collect()
}

/// Maps a localized genre label into canonical taste slug (exact match to web `recommendationEngine.ts`)
fn map_genre_to_taste_slug(raw: &str) -> &'static str {
    let n = normalize_vn(raw);
    if n.contains("kinh di") || n.contains("giat gan") || n.contains("gay can") || n.contains("horror") || n.contains("thriller") {
        "kinh-di"
    } else if n.contains("tinh cam") || n.contains("lang man") || n.contains("romance") {
        "tinh-cam"
    } else if n.contains("hoat hinh") || n.contains("anime") || n.contains("animation") {
        "hoat-hinh"
    } else if n.contains("hanh dong") || n.contains("vo thuat") || n.contains("phieu luu") || n.contains("action") {
        "hanh-dong"
    } else if n.contains("hai") || n.contains("comedy") {
        "phim-hai"
    } else if n.contains("vien tuong") || n.contains("khoa hoc") || n.contains("fantasy") || n.contains("than thoai") {
        "khoa-hoc-vien-tuong"
    } else if n.contains("bi an") || n.contains("mystery") {
        "bi-an"
    } else if n.contains("hinh su") || n.contains("toi pham") || n.contains("crime") {
        "hinh-su"
    } else if n.contains("tam ly") || n.contains("chinh kich") || n.contains("gia dinh") || n.contains("drama") {
        "tam-ly"
    } else {
        "khac"
    }
}

fn taste_genre_label(slug: &str) -> Option<&'static str> {
    match slug {
        "kinh-di" => Some("Kinh dị"),
        "tinh-cam" => Some("Tình cảm"),
        "hanh-dong" => Some("Hành động"),
        "hoat-hinh" => Some("Hoạt hình"),
        "phim-hai" => Some("Hài hước"),
        "tam-ly" => Some("Tâm lý"),
        "khoa-hoc-vien-tuong" => Some("Viễn tưởng"),
        "bi-an" => Some("Bí ẩn"),
        "hinh-su" => Some("Hình sự"),
        _ => None,
    }
}

struct TasteProfile {
    top_countries: HashMap<String, f64>,
    top_genres: HashMap<String, f64>,
    favorite_country: Option<String>,
    favorite_genres: Vec<String>,
    watched_slugs: HashSet<String>,
    total_watched: usize,
}

fn build_taste_profile(
    watch_history: &[WatchProgressRecord],
    catalog_lookup: &HashMap<String, MovieCard>,
) -> TasteProfile {
    let mut top_countries: HashMap<String, f64> = HashMap::new();
    let mut top_genres: HashMap<String, f64> = HashMap::new();
    let mut watched_slugs = HashSet::new();

    for (idx, wp) in watch_history.iter().enumerate() {
        watched_slugs.insert(wp.movie_slug.clone());
        let recency_weight = (2.0 - (idx as f64 * 0.15)).max(0.5);

        if let Some(m) = catalog_lookup.get(&wp.movie_slug) {
            if !m.country_slug.is_empty() && m.country_slug != "trung-quoc" {
                *top_countries.entry(m.country_slug.clone()).or_insert(0.0) += 2.0 * recency_weight;
            }
            for (g_idx, g) in m.genres.iter().enumerate() {
                let slug = map_genre_to_taste_slug(g);
                if slug == "khac" {
                    continue;
                }
                let base = if slug == "tam-ly" {
                    1.2
                } else if g_idx == 0 {
                    3.0
                } else {
                    2.2
                };
                *top_genres.entry(slug.to_string()).or_insert(0.0) += base * recency_weight;
            }
        } else {
            // Infer lightweight taste signal from watched title/subtitle when not in current page-1 pools
            let combined = normalize_vn(&format!("{} {}", wp.movie_title, wp.sub_title));
            if combined.contains("quy") || combined.contains("ma ") || combined.contains("horror") || combined.contains("demon") {
                *top_genres.entry("kinh-di".to_string()).or_insert(0.0) += 2.5 * recency_weight;
            }
            if combined.contains("lua dan") || combined.contains("war") || combined.contains("chien") {
                *top_genres.entry("hanh-dong".to_string()).or_insert(0.0) += 2.0 * recency_weight;
            }
        }
    }

    let favorite_country = top_countries
        .iter()
        .max_by(|a, b| a.1.partial_cmp(b.1).unwrap_or(std::cmp::Ordering::Equal))
        .map(|(k, _)| k.clone());

    let mut genre_pairs: Vec<(String, f64)> = top_genres.iter().map(|(k, v)| (k.clone(), *v)).collect();
    genre_pairs.sort_by(|a, b| b.1.partial_cmp(&a.1).unwrap_or(std::cmp::Ordering::Equal));
    let favorite_genres: Vec<String> = genre_pairs.into_iter().take(3).map(|(k, _)| k).collect();

    TasteProfile {
        top_countries,
        top_genres,
        favorite_country,
        favorite_genres,
        watched_slugs,
        total_watched: watch_history.len(),
    }
}

fn curate_personalized_row(
    all_pool: &[MovieCard],
    profile: &TasteProfile,
    china_slugs: &HashSet<String>,
    thai_filter_set: &HashSet<String>,
    hero: Option<&MovieCard>,
) -> Option<HomeRowData> {
    if profile.total_watched == 0 || profile.favorite_genres.is_empty() {
        return None;
    }

    let specific_favs: Vec<String> = profile
        .favorite_genres
        .iter()
        .filter(|s| s.as_str() != "tam-ly")
        .cloned()
        .collect();
    let target_favs = if !specific_favs.is_empty() {
        specific_favs
    } else {
        profile.favorite_genres.clone()
    };
    let target_set: HashSet<&str> = target_favs.iter().map(|s| s.as_str()).collect();

    let mut seen = HashSet::new();
    let mut strict: Vec<(MovieCard, f64)> = Vec::new();
    let mut fallback: Vec<(MovieCard, f64)> = Vec::new();

    for m in all_pool {
        if let Some(h) = hero {
            if m.slug == h.slug {
                continue;
            }
        }
        if profile.watched_slugs.contains(&m.slug) || !seen.insert(m.slug.clone()) {
            continue;
        }
        if is_chinese_movie(m, china_slugs) || is_disallowed_thai_movie(m, thai_filter_set) {
            continue;
        }

        let m_slugs: Vec<&'static str> = m
            .genres
            .iter()
            .map(|g| map_genre_to_taste_slug(g))
            .filter(|s| *s != "khac")
            .collect();
        let matched: Vec<&str> = m_slugs
            .iter()
            .copied()
            .filter(|s| target_set.contains(s))
            .collect();

        let mut score = 90.0;
        if let Some(cs) = profile.top_countries.get(&m.country_slug) {
            score += cs * 5.0;
        }
        for s in &m_slugs {
            if let Some(pos) = target_favs.iter().position(|f| f == s) {
                let mult = match pos {
                    0 => 3.0,
                    1 => 1.8,
                    _ => 1.1,
                };
                let aff = profile.top_genres.get(*s).copied().unwrap_or(2.0);
                score += 40.0 * mult + aff * 12.0;
            } else if let Some(aff) = profile.top_genres.get(*s) {
                score += aff * 4.0;
            }
        }
        if m.year >= current_year() - 1 {
            score += 5.0;
        }

        if !matched.is_empty() {
            strict.push((m.clone(), score));
        } else {
            fallback.push((m.clone(), score));
        }
    }

    strict.sort_by(|a, b| b.1.partial_cmp(&a.1).unwrap_or(std::cmp::Ordering::Equal));
    let picks: Vec<MovieCard> = if !strict.is_empty() {
        strict.into_iter().take(12).map(|(m, _)| m).collect()
    } else {
        fallback.sort_by(|a, b| b.1.partial_cmp(&a.1).unwrap_or(std::cmp::Ordering::Equal));
        fallback.into_iter().take(12).map(|(m, _)| m).collect()
    };

    if picks.is_empty() {
        return None;
    }

    // Build accurate genre-matched title (exact web fix: tags ALWAYS match actual displayed movies!)
    let mut counts: HashMap<&str, usize> = HashMap::new();
    for m in &picks {
        for g in &m.genres {
            let s = map_genre_to_taste_slug(g);
            if s != "khac" {
                *counts.entry(s).or_insert(0) += 1;
            }
        }
    }

    let mut labels = Vec::new();
    let mut used = HashSet::new();
    for fav in &profile.favorite_genres {
        if counts.get(fav.as_str()).copied().unwrap_or(0) > 0 {
            if let Some(lbl) = taste_genre_label(fav) {
                labels.push(lbl);
                used.insert(fav.as_str());
            }
        }
    }
    let mut secondary: Vec<(&str, usize)> = counts
        .iter()
        .filter(|(s, c)| !used.contains(**s) && **s != "tam-ly" && **c >= 2)
        .map(|(s, c)| (*s, *c))
        .collect();
    secondary.sort_by(|a, b| b.1.cmp(&a.1));
    for (s, _) in secondary {
        if labels.len() >= 3 {
            break;
        }
        if let Some(lbl) = taste_genre_label(s) {
            labels.push(lbl);
        }
    }

    let title = if !labels.is_empty() {
        format!("Gợi ý theo gu của bạn: Phim {}", labels.join(", "))
    } else {
        "Gợi ý dành riêng cho bạn".to_string()
    };

    Some(HomeRowData {
        id: "personalized-picks".to_string(),
        title,
        row_type: "standard".to_string(),
        movies: picks,
    })
}

/// Fetch Real Netflix Vietnam Weekly Top 10 (Series & Films) + TMDB Apple TV+, HBO & Max, and Disney+ Top 10 rows.
/// Accepts pre-fetched raw payloads from Stage 1 so network calls overlap in parallel!
#[allow(clippy::too_many_arguments)]
async fn fetch_platform_top10_rows(
    client: &Client,
    china_slugs: &HashSet<String>,
    thai_filter_set: &HashSet<String>,
    catalog_by_tmdb: &HashMap<String, MovieCard>,
    catalog_by_title: &HashMap<String, MovieCard>,
    prefetched_nf_json: Option<Value>,
    prefetched_apple: Option<Vec<Value>>,
    prefetched_hbo: Option<Vec<Value>>,
    prefetched_disney: Option<Vec<Value>>,
) -> (
    Vec<MovieCard>,
    Vec<MovieCard>,
    Vec<MovieCard>,
    Vec<MovieCard>,
    Vec<MovieCard>,
) {
    if let Ok(guard) = top10_cache().lock() {
        if let Some(ref c) = *guard {
            if c.fetched_at.elapsed().as_secs() < 7200 {
                return (
                    c.netflix_series.clone(),
                    c.netflix_films.clone(),
                    c.apple_tv.clone(),
                    c.hbo_max.clone(),
                    c.disney_plus.clone(),
                );
            }
        }
    }

    let nf_json = match prefetched_nf_json {
        Some(v) => Some(v),
        None => fetch_netflix_top10_raw_json(client).await,
    };
    let (nf_tv, nf_films) = parse_real_netflix_vn_top10(nf_json, thai_filter_set, catalog_by_tmdb, catalog_by_title);

    let r_apple = match prefetched_apple {
        Some(v) => v,
        None => {
            let url = format!(
                "https://api.themoviedb.org/3/discover/tv?api_key={}&language=vi-VN&sort_by=popularity.desc&with_networks=2552&page=1",
                TMDB_API_KEY
            );
            fetch_tmdb_discover(client, &url).await
        }
    };
    let r_hbo = match prefetched_hbo {
        Some(v) => v,
        None => {
            let url = format!(
                "https://api.themoviedb.org/3/discover/tv?api_key={}&language=vi-VN&sort_by=popularity.desc&with_networks=49&page=1",
                TMDB_API_KEY
            );
            fetch_tmdb_discover(client, &url).await
        }
    };
    let r_disney = match prefetched_disney {
        Some(v) => v,
        None => {
            let url = format!(
                "https://api.themoviedb.org/3/discover/tv?api_key={}&language=vi-VN&sort_by=popularity.desc&with_networks=2739&page=1",
                TMDB_API_KEY
            );
            fetch_tmdb_discover(client, &url).await
        }
    };

    let sem = std::sync::Arc::new(Semaphore::new(16));

    let (apple, hbo, disney) = tokio::join!(
        build_top10_cards(client, r_apple, "series", "apple", "Apple TV+", china_slugs, thai_filter_set, catalog_by_tmdb, catalog_by_title, sem.clone()),
        build_top10_cards(client, r_hbo, "series", "hbo", "HBO", china_slugs, thai_filter_set, catalog_by_tmdb, catalog_by_title, sem.clone()),
        build_top10_cards(client, r_disney, "series", "disney", "Disney+", china_slugs, thai_filter_set, catalog_by_tmdb, catalog_by_title, sem.clone()),
    );

    if let Ok(mut guard) = top10_cache().lock() {
        *guard = Some(CachedTop10 {
            netflix_series: nf_tv.clone(),
            netflix_films: nf_films.clone(),
            apple_tv: apple.clone(),
            hbo_max: hbo.clone(),
            disney_plus: disney.clone(),
            fetched_at: Instant::now(),
        });
    }

    (nf_tv, nf_films, apple, hbo, disney)
}

async fn fetch_netflix_top10_raw_json(client: &Client) -> Option<Value> {
    let resp = client.get("https://www.lixfnet.cv/api/netflix-top10").send().await.ok()?;
    if !resp.status().is_success() {
        return None;
    }
    resp.json::<Value>().await.ok()
}

fn parse_real_netflix_vn_top10(
    json_opt: Option<Value>,
    thai_filter_set: &HashSet<String>,
    catalog_by_tmdb: &HashMap<String, MovieCard>,
    catalog_by_title: &HashMap<String, MovieCard>,
) -> (Vec<MovieCard>, Vec<MovieCard>) {
    let Some(json) = json_opt else {
        return (Vec::new(), Vec::new());
    };

    let parse_arr = |key: &str, default_type: &str| -> Vec<MovieCard> {
        let Some(arr) = json.get(key).and_then(|x| x.as_array()) else {
            return Vec::new();
        };
        let mut out = Vec::new();
        for (i, item) in arr.iter().enumerate() {
            let title = item.get("title").and_then(|x| x.as_str()).unwrap_or("").trim().to_string();
            if title.is_empty() {
                continue;
            }
            let sub_title = item.get("subTitle").and_then(|x| x.as_str()).unwrap_or("").trim().to_string();
            let tmdb_id = item
                .get("tmdbId")
                .or_else(|| item.get("tmdb").and_then(|t| t.get("id")))
                .and_then(|x| {
                    x.as_i64()
                        .map(|n| n.to_string())
                        .or_else(|| x.as_str().map(|s| s.to_string()))
                })
                .filter(|s| !s.is_empty() && s != "0");
            let tmdb_type = item
                .get("tmdb")
                .and_then(|t| t.get("type"))
                .and_then(|x| x.as_str())
                .map(|s| s.to_string())
                .or_else(|| Some(if default_type == "series" { "tv".to_string() } else { "movie".to_string() }));

            let raw_slug = item
                .get("sourceSlugs")
                .and_then(|s| s.get("phimapi"))
                .and_then(|x| x.as_str())
                .or_else(|| item.get("slug").and_then(|x| x.as_str()))
                .unwrap_or("")
                .trim()
                .to_string();

            let year = item.get("year").and_then(|x| x.as_i64()).unwrap_or(0) as i32;

            // Upgrade slug to an instant catalog match ONLY when media_type + TMDB ID / year strictly match!
            let tmdb_key = tmdb_id.as_ref().map(|tid| format!("{}:{}", default_type, tid));
            let title_key = format!("{}:{}", default_type, normalize_vn(&title));
            let sub_key = format!("{}:{}", default_type, normalize_vn(&sub_title));
            let max_yr_diff = if default_type == "series" { 8 } else { 1 };
            let is_compatible = |hit: &MovieCard| -> bool {
                if hit.movie_type != default_type {
                    return false;
                }
                if let (Some(ref et), Some(ref ht)) = (&tmdb_id, &hit.tmdb_id) {
                    if et != ht {
                        return false;
                    }
                }
                if year > 0 && hit.year > 0 && (year - hit.year).abs() > max_yr_diff {
                    return false;
                }
                true
            };

            let matched = tmdb_key
                .as_ref()
                .and_then(|k| catalog_by_tmdb.get(k))
                .filter(|h| is_compatible(h))
                .or_else(|| catalog_by_title.get(&title_key).filter(|h| is_compatible(h)))
                .or_else(|| {
                    if sub_title.is_empty() {
                        None
                    } else {
                        catalog_by_title.get(&sub_key).filter(|h| is_compatible(h))
                    }
                });

            let slug = if let Some(hit) = matched {
                hit.slug.clone()
            } else {
                // Encode full verification metadata so `fetch_movie_detail` NEVER opens a wrong movie (e.g. Mai 2024 VN vs Mai 2022 India)!
                // Format: primary_slug||title||sub_title||tmdb_id||movie_type||year
                let base_slug = if raw_slug.is_empty() { "lookup" } else { raw_slug.as_str() };
                let clean_t = title.replace("||", " ");
                let clean_s = sub_title.replace("||", " ");
                let tid_s = tmdb_id.as_deref().unwrap_or("");
                format!(
                    "{}||{}||{}||{}||{}||{}",
                    base_slug, clean_t, clean_s, tid_s, default_type, year
                )
            };

            let poster_url = item.get("posterUrl").and_then(|x| x.as_str()).unwrap_or("").to_string();
            let backdrop_url = item
                .get("backdropUrl")
                .and_then(|x| x.as_str())
                .unwrap_or(&poster_url)
                .to_string();
            let logo_url = item
                .get("logoUrl")
                .and_then(|x| x.as_str())
                .filter(|s| !s.is_empty())
                .map(|s| s.to_string());
            let rating = item
                .get("tmdb")
                .and_then(|t| t.get("voteAverage"))
                .and_then(|x| x.as_f64())
                .unwrap_or(8.0);
            let genres: Vec<String> = item
                .get("genres")
                .and_then(|g| g.as_array())
                .map(|a| a.iter().filter_map(|v| v.as_str().map(|s| s.to_string())).collect())
                .unwrap_or_default();

            let card = MovieCard {
                id: item
                    .get("id")
                    .and_then(|x| x.as_str())
                    .unwrap_or(&slug)
                    .to_string(),
                slug,
                title,
                sub_title,
                movie_type: default_type.to_string(),
                year,
                quality: matched.map(|m| m.quality.clone()).unwrap_or_else(|| "FHD".to_string()),
                lang: matched.map(|m| m.lang.clone()).unwrap_or_else(|| "Vietsub".to_string()),
                episode_current: matched
                    .map(|m| m.episode_current.clone())
                    .unwrap_or_else(|| if default_type == "series" { "Series".to_string() } else { "Full".to_string() }),
                poster_url,
                backdrop_url,
                logo_url,
                ribbon: matched.and_then(|m| m.ribbon.clone()),
                tmdb_id,
                tmdb_type,
                rating,
                genres,
                country: matched.map(|m| m.country.clone()).unwrap_or_default(),
                country_slug: matched.map(|m| m.country_slug.clone()).unwrap_or_default(),
                rank: Some((i + 1) as i32),
                platform: Some("netflix".to_string()),
                platform_name: Some("Netflix".to_string()),
            };

            if !is_disallowed_thai_movie(&card, thai_filter_set) {
                out.push(card);
            }
        }
        // Re-index ranks cleanly 1..=N
        for (idx, c) in out.iter_mut().enumerate() {
            c.rank = Some((idx + 1) as i32);
        }
        out
    };

    (parse_arr("series", "series"), parse_arr("films", "movie"))
}

async fn fetch_tmdb_discover(client: &Client, url: &str) -> Vec<Value> {
    let resp = match client.get(url).send().await {
        Ok(r) if r.status().is_success() => r,
        _ => return Vec::new(),
    };
    let json: Value = match resp.json().await {
        Ok(v) => v,
        Err(_) => return Vec::new(),
    };
    json.get("results")
        .and_then(|r| r.as_array())
        .cloned()
        .unwrap_or_default()
}

fn tmdb_genre_ids_to_names(ids: &[i64]) -> Vec<String> {
    let mut out = Vec::new();
    for id in ids {
        let name = match *id {
            28 | 10759 => "Hành Động",
            12 => "Phiêu Lưu",
            16 => "Hoạt Hình",
            35 => "Hài Hước",
            80 => "Hình Sự",
            99 => "Tài Liệu",
            18 => "Chính Kịch",
            10751 => "Gia Đình",
            14 | 10765 => "Viễn Tưởng",
            27 => "Kinh Dị",
            9648 => "Bí Ẩn",
            10749 => "Tình Cảm",
            878 => "Khoa Học",
            53 => "Gây Cấn",
            10752 => "Chiến Tranh",
            _ => continue,
        };
        if !out.iter().any(|x| x == name) {
            out.push(name.to_string());
        }
    }
    out
}

#[allow(clippy::too_many_arguments)]
async fn build_top10_cards(
    client: &Client,
    items: Vec<Value>,
    media_type: &str,
    platform: &str,
    platform_name: &str,
    china_slugs: &HashSet<String>,
    thai_filter_set: &HashSet<String>,
    catalog_by_tmdb: &HashMap<String, MovieCard>,
    catalog_by_title: &HashMap<String, MovieCard>,
    sem: std::sync::Arc<Semaphore>,
) -> Vec<MovieCard> {
    let mut candidates = Vec::new();
    for item in items {
        let orig_lang = item
            .get("original_language")
            .and_then(|x| x.as_str())
            .unwrap_or("");
        if orig_lang == "zh" || orig_lang == "cn" {
            continue;
        }
        let genre_ids: Vec<i64> = item
            .get("genre_ids")
            .and_then(|x| x.as_array())
            .map(|a| a.iter().filter_map(|v| v.as_i64()).collect())
            .unwrap_or_default();
        if orig_lang == "th" && !genre_ids.contains(&27) && !genre_ids.contains(&53) {
            continue;
        }
        let poster_path = item.get("poster_path").and_then(|x| x.as_str()).unwrap_or("");
        if poster_path.is_empty() {
            continue;
        }
        candidates.push((item, genre_ids));
        if candidates.len() >= 12 {
            break;
        }
    }

    let mut handles = Vec::new();
    for (item, genre_ids) in candidates {
        let client_c = client.clone();
        let media_type_s = media_type.to_string();
        let platform_s = platform.to_string();
        let platform_name_s = platform_name.to_string();
        let sem_c = sem.clone();

        let tmdb_id = item.get("id").and_then(|x| x.as_i64()).unwrap_or(0).to_string();
        let title = item
            .get("title")
            .or_else(|| item.get("name"))
            .and_then(|x| x.as_str())
            .unwrap_or("")
            .trim()
            .to_string();
        let sub_title = item
            .get("original_title")
            .or_else(|| item.get("original_name"))
            .and_then(|x| x.as_str())
            .unwrap_or("")
            .trim()
            .to_string();
        let date_str = item
            .get("release_date")
            .or_else(|| item.get("first_air_date"))
            .and_then(|x| x.as_str())
            .unwrap_or("");
        let year: i32 = date_str.get(0..4).and_then(|s| s.parse().ok()).unwrap_or(0);
        let poster_url = format!(
            "https://image.tmdb.org/t/p/w500{}",
            item.get("poster_path").and_then(|x| x.as_str()).unwrap_or("")
        );
        let backdrop_url = item
            .get("backdrop_path")
            .and_then(|x| x.as_str())
            .map(|p| format!("https://image.tmdb.org/t/p/w1280{}", p))
            .unwrap_or_else(|| poster_url.clone());
        let rating = item.get("vote_average").and_then(|x| x.as_f64()).unwrap_or(0.0);
        let genres = tmdb_genre_ids_to_names(&genre_ids);

        // 1. Instant 0ms lookup against already-fetched PhimAPI catalog (strictly keyed by media_type!)
        let max_yr_diff = if media_type_s == "series" { 8 } else { 1 };
        let tmdb_key = format!("{}:{}", media_type_s, tmdb_id);
        let title_key = format!("{}:{}", media_type_s, normalize_vn(&title));
        let sub_key = format!("{}:{}", media_type_s, normalize_vn(&sub_title));
        let local_hit = catalog_by_tmdb
            .get(&tmdb_key)
            .or_else(|| {
                catalog_by_title.get(&title_key).filter(|c| {
                    (c.tmdb_id.is_none() || c.tmdb_id.as_deref() == Some(tmdb_id.as_str()))
                        && (year == 0 || c.year == 0 || (year - c.year).abs() <= max_yr_diff)
                })
            })
            .or_else(|| {
                if sub_title.is_empty() {
                    None
                } else {
                    catalog_by_title.get(&sub_key).filter(|c| {
                        (c.tmdb_id.is_none() || c.tmdb_id.as_deref() == Some(tmdb_id.as_str()))
                            && (year == 0 || c.year == 0 || (year - c.year).abs() <= max_yr_diff)
                    })
                }
            })
            .cloned();

        let h = tokio::spawn(async move {
            let matched = if let Some(hit) = local_hit {
                Some(hit)
            } else {
                let _permit = sem_c.acquire_owned().await.ok()?;
                let query = if !sub_title.is_empty() && sub_title.is_ascii() {
                    &sub_title
                } else {
                    &title
                };
                let results = tokio::time::timeout(
                    std::time::Duration::from_secs(5),
                    search_movies_raw(&client_c, query, 1),
                )
                .await
                .unwrap_or_default();
                let t_norm = normalize_vn(&title);
                let s_norm = normalize_vn(&sub_title);
                let want_series = media_type_s == "series";
                // Strict cross-verification: match by TMDB ID + media type first, then normalized title + year + media type!
                results
                    .iter()
                    .find(|c| {
                        c.tmdb_id.as_deref() == Some(tmdb_id.as_str())
                            && (c.movie_type == "series") == want_series
                    })
                    .or_else(|| {
                        results.iter().find(|c| {
                            let c_is_series = c.movie_type == "series";
                            if want_series != c_is_series {
                                return false;
                            }
                            if let Some(ref ctid) = c.tmdb_id {
                                if !ctid.is_empty() && ctid != &tmdb_id {
                                    return false;
                                }
                            }
                            if year > 0 && c.year > 0 && (year - c.year).abs() > max_yr_diff {
                                return false;
                            }
                            let ct = normalize_vn(&c.title);
                            let cs = normalize_vn(&c.sub_title);
                            (!t_norm.is_empty() && (ct == t_norm || cs == t_norm))
                                || (!s_norm.is_empty() && (cs == s_norm || ct == s_norm))
                        })
                    })
                    .cloned()
            };

            // Only include Top 10 items that actually have a verified playable PhimAPI match!
            let hit = matched?;
            Some(MovieCard {
                id: hit.id,
                slug: hit.slug,
                title: if !title.is_empty() { title } else { hit.title },
                sub_title: if !sub_title.is_empty() { sub_title } else { hit.sub_title },
                movie_type: media_type_s.clone(),
                year: if year > 0 { year } else { hit.year },
                quality: hit.quality,
                lang: hit.lang,
                episode_current: hit.episode_current,
                poster_url,
                backdrop_url,
                logo_url: hit.logo_url,
                ribbon: hit.ribbon,
                tmdb_id: Some(tmdb_id),
                tmdb_type: Some(if media_type_s == "series" { "tv".to_string() } else { "movie".to_string() }),
                rating: if rating > 0.0 { rating } else { hit.rating },
                genres: if !genres.is_empty() { genres } else { hit.genres },
                country: hit.country,
                country_slug: hit.country_slug,
                rank: None,
                platform: Some(platform_s),
                platform_name: Some(platform_name_s),
            })
        });
        handles.push(h);
    }

    let mut out = Vec::new();
    let mut seen = HashSet::new();
    for h in handles {
        if let Ok(Some(mut card)) = h.await {
            if !seen.insert(card.slug.clone()) {
                continue;
            }
            if is_chinese_movie(&card, china_slugs) || is_disallowed_thai_movie(&card, thai_filter_set) {
                continue;
            }
            card.rank = Some((out.len() + 1) as i32);
            out.push(card);
            if out.len() >= 10 {
                break;
            }
        }
    }
    out
}

/// Full Web-Parity Home Catalog Orchestrator (ALL 6 web rules):
/// 1. Hide Chinese content (6 pages + multi-layer script/keyword check)
/// 2. Hide non-horror Thai content (keep Thai Horror / Thriller only)
/// 3. Exact web `TẬP MỚI` / `PHIM MỚI` ribbon conditions
/// 4. Deduplicate Hero & rows + sort Vietnamese feature films newest-first
/// 5. Full Country/Genre rows + Platform Top 10 Portrait Rows (Netflix VN, Apple TV+, HBO & Max, Disney+)
/// 6. Taste-based Personalized Row + Dynamic Row Ranking from user's local watch history!
pub async fn build_full_home_catalog(
    client: &Client,
    watch_history: &[WatchProgressRecord],
) -> HomeCatalogResponse {
    let url_apple = format!(
        "https://api.themoviedb.org/3/discover/tv?api_key={}&language=vi-VN&sort_by=popularity.desc&with_networks=2552&page=1",
        TMDB_API_KEY
    );
    let url_hbo = format!(
        "https://api.themoviedb.org/3/discover/tv?api_key={}&language=vi-VN&sort_by=popularity.desc&with_networks=49&page=1",
        TMDB_API_KEY
    );
    let url_disney = format!(
        "https://api.themoviedb.org/3/discover/tv?api_key={}&language=vi-VN&sort_by=popularity.desc&with_networks=2739&page=1",
        TMDB_API_KEY
    );

    let top10_is_warm = top10_cache()
        .lock()
        .ok()
        .and_then(|g| g.as_ref().map(|c| c.fetched_at.elapsed().as_secs() < 7200))
        .unwrap_or(false);

    // Overlap Netflix Top 10 + TMDB discovers IN PARALLEL with PhimAPI lists so cold boot is 3x faster!
    let (
        (china_slugs, thai_filter_set),
        raw_latest1,
        raw_latest2,
        raw_vn1,
        raw_vn2,
        raw_kr,
        raw_us,
        raw_thai_horror,
        raw_jp,
        raw_shows,
        raw_action,
        raw_features,
        raw_series,
        raw_anime,
        raw_romance,
        raw_horror,
        prefetched_nf_json,
        prefetched_apple,
        prefetched_hbo,
        prefetched_disney,
    ) = tokio::join!(
        get_filter_sets(client),
        fetch_list_with_options(client, format!("{}/danh-sach/phim-moi-cap-nhat-v3?page=1", PHIMAPI_BASE), true, "", ""),
        fetch_list_with_options(client, format!("{}/danh-sach/phim-moi-cap-nhat-v3?page=2", PHIMAPI_BASE), false, "", ""),
        fetch_list_with_options(client, format!("{}/v1/api/quoc-gia/viet-nam?page=1&limit=18", PHIMAPI_BASE), false, "Việt Nam", "viet-nam"),
        fetch_list_with_options(client, format!("{}/v1/api/quoc-gia/viet-nam?page=2&limit=18", PHIMAPI_BASE), false, "Việt Nam", "viet-nam"),
        fetch_list_with_options(client, format!("{}/v1/api/quoc-gia/han-quoc?page=1&limit=18", PHIMAPI_BASE), false, "Hàn Quốc", "han-quoc"),
        fetch_list_with_options(client, format!("{}/v1/api/quoc-gia/au-my?page=1&limit=18", PHIMAPI_BASE), false, "Âu Mỹ", "au-my"),
        fetch_list_with_options(client, format!("{}/v1/api/quoc-gia/thai-lan?category=kinh-di&page=1&limit=18", PHIMAPI_BASE), false, "Thái Lan", "thai-lan"),
        fetch_list_with_options(client, format!("{}/v1/api/quoc-gia/nhat-ban?page=1&limit=18", PHIMAPI_BASE), false, "Nhật Bản", "nhat-ban"),
        fetch_list_with_options(client, format!("{}/v1/api/danh-sach/tv-shows?page=1&limit=18", PHIMAPI_BASE), false, "", ""),
        fetch_list_with_options(client, format!("{}/v1/api/the-loai/hanh-dong?page=1&limit=18", PHIMAPI_BASE), false, "", ""),
        fetch_list_with_options(client, format!("{}/v1/api/danh-sach/phim-le?page=1&limit=24", PHIMAPI_BASE), false, "", ""),
        fetch_list_with_options(client, format!("{}/v1/api/danh-sach/phim-bo?page=1&limit=24", PHIMAPI_BASE), false, "", ""),
        fetch_list_with_options(client, format!("{}/v1/api/danh-sach/hoat-hinh?page=1&limit=24", PHIMAPI_BASE), false, "", ""),
        fetch_list_with_options(client, format!("{}/v1/api/the-loai/tinh-cam?page=1&limit=18", PHIMAPI_BASE), false, "", ""),
        fetch_list_with_options(client, format!("{}/v1/api/the-loai/kinh-di?page=1&limit=18", PHIMAPI_BASE), false, "", ""),
        async { if top10_is_warm { None } else { fetch_netflix_top10_raw_json(client).await } },
        async { if top10_is_warm { None } else { Some(fetch_tmdb_discover(client, &url_apple).await) } },
        async { if top10_is_warm { None } else { Some(fetch_tmdb_discover(client, &url_hbo).await) } },
        async { if top10_is_warm { None } else { Some(fetch_tmdb_discover(client, &url_disney).await) } },
    );

    // Apply Rule 1 (no China) + Rule 2 (Thai horror only) + per-row dedupe
    let clean_latest1 = filter_clean_list(raw_latest1, &china_slugs, &thai_filter_set, 12);
    let clean_latest2 = filter_clean_list(raw_latest2, &china_slugs, &thai_filter_set, 12);

    // Rule 4: Vietnamese movies sort standalone feature films newest-first, followed by series
    let mut vn_combined = raw_vn1;
    vn_combined.extend(raw_vn2);
    let vn_clean = filter_clean_list(vn_combined, &china_slugs, &thai_filter_set, 24);
    let (mut vn_movies, vn_series): (Vec<MovieCard>, Vec<MovieCard>) = vn_clean
        .into_iter()
        .partition(|m| m.movie_type == "movie");
    vn_movies.sort_by(|a, b| b.year.cmp(&a.year));
    vn_movies.extend(vn_series);
    let clean_vn: Vec<MovieCard> = vn_movies.into_iter().take(14).collect();

    let clean_kr = filter_clean_list(raw_kr, &china_slugs, &thai_filter_set, 14);
    let clean_us = filter_clean_list(raw_us, &china_slugs, &thai_filter_set, 14);
    let clean_thai = filter_clean_list(raw_thai_horror, &china_slugs, &thai_filter_set, 12);
    let clean_jp = filter_clean_list(raw_jp, &china_slugs, &thai_filter_set, 14);
    let clean_shows = filter_clean_list(raw_shows, &china_slugs, &thai_filter_set, 12);
    let clean_action = filter_clean_list(raw_action, &china_slugs, &thai_filter_set, 12);
    let clean_features = filter_clean_list(raw_features, &china_slugs, &thai_filter_set, 18);
    let clean_series = filter_clean_list(raw_series, &china_slugs, &thai_filter_set, 18);
    let clean_anime = filter_clean_list(raw_anime, &china_slugs, &thai_filter_set, 18);
    let clean_romance = filter_clean_list(raw_romance, &china_slugs, &thai_filter_set, 12);
    let clean_horror = filter_clean_list(raw_horror, &china_slugs, &thai_filter_set, 12);

    // Build fast lookup maps for Top 10 PhimAPI matching & Taste Profile analysis
    let mut catalog_by_slug: HashMap<String, MovieCard> = HashMap::new();
    let mut catalog_by_tmdb: HashMap<String, MovieCard> = HashMap::new();
    let mut catalog_by_title: HashMap<String, MovieCard> = HashMap::new();
    let mut all_pool: Vec<MovieCard> = Vec::new();

    for pool in [
        &clean_latest1,
        &clean_latest2,
        &clean_vn,
        &clean_kr,
        &clean_us,
        &clean_thai,
        &clean_jp,
        &clean_shows,
        &clean_action,
        &clean_features,
        &clean_series,
        &clean_anime,
        &clean_romance,
        &clean_horror,
    ] {
        for m in pool {
            catalog_by_slug.entry(m.slug.clone()).or_insert_with(|| m.clone());
            if let Some(ref tid) = m.tmdb_id {
                catalog_by_tmdb
                    .entry(format!("{}:{}", m.movie_type, tid))
                    .or_insert_with(|| m.clone());
            }
            let tn = normalize_vn(&m.title);
            if !tn.is_empty() {
                catalog_by_title
                    .entry(format!("{}:{}", m.movie_type, tn))
                    .or_insert_with(|| m.clone());
            }
            let sn = normalize_vn(&m.sub_title);
            if !sn.is_empty() {
                catalog_by_title
                    .entry(format!("{}:{}", m.movie_type, sn))
                    .or_insert_with(|| m.clone());
            }
            all_pool.push(m.clone());
        }
    }

    // Fetch Platform Top 10 rows using pre-fetched raw JSON/TMDB arrays from Stage 1!
    let (nf_series, nf_films, apple_tv, hbo_max, disney_plus) = fetch_platform_top10_rows(
        client,
        &china_slugs,
        &thai_filter_set,
        &catalog_by_tmdb,
        &catalog_by_title,
        prefetched_nf_json,
        prefetched_apple,
        prefetched_hbo,
        prefetched_disney,
    )
    .await;

    // Pick Hero Banner from clean pools — check up to 4 candidates in parallel and ALWAYS prefer one with a crisp TMDB Logo!
    let seed = (SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_secs() / 60)
        .unwrap_or(0)) as usize;

    let hero_pools: Vec<(&str, &Vec<MovieCard>)> = vec![
        ("Top 10 Series tại Việt Nam", &nf_series),
        ("Top 10 Phim lẻ tại Việt Nam", &nf_films),
        ("Mới cập nhật hôm nay", &clean_latest1),
        ("Điện ảnh & Series Hàn Quốc", &clean_kr),
        ("Phim điện ảnh Âu Mỹ bom tấn", &clean_us),
        ("Phim & Anime Nhật Bản đặc sắc", &clean_jp),
        ("Phim Hành động kịch tính", &clean_action),
    ];

    let mut hero_shortlist: Vec<(String, MovieCard)> = Vec::new();
    let valid_hero_pools: Vec<(&str, &Vec<MovieCard>)> = hero_pools
        .into_iter()
        .filter(|(_, l)| !l.is_empty())
        .collect();

    if !valid_hero_pools.is_empty() {
        for offset in 0..valid_hero_pools.len().min(4) {
            let (badge, pool) = valid_hero_pools[(seed + offset) % valid_hero_pools.len()];
            let pick = pool
                .iter()
                .take(6)
                .find(|m| m.logo_url.is_some())
                .or_else(|| pool.iter().take(6).find(|m| m.tmdb_id.is_some()))
                .or_else(|| pool.first());
            if let Some(m) = pick {
                if !hero_shortlist.iter().any(|(_, x)| x.slug == m.slug) {
                    hero_shortlist.push((badge.to_string(), m.clone()));
                }
            }
        }
    }

    // Enrich shortlist candidates' TMDB logos in parallel and pick the FIRST one with a real Logo PNG!
    let mut enrich_handles = Vec::new();
    for (badge, mut card) in hero_shortlist {
        let client_c = client.clone();
        enrich_handles.push(tokio::spawn(async move {
            if card.logo_url.is_none() {
                let mt = card
                    .tmdb_type
                    .as_deref()
                    .unwrap_or(if card.movie_type == "series" { "tv" } else { "movie" });
                let art = if let Some(ref tid) = card.tmdb_id {
                    fetch_tmdb_artwork(&client_c, tid, mt).await
                } else {
                    crate::phimapi::search_tmdb_artwork_by_title(
                        &client_c,
                        &card.title,
                        &card.sub_title,
                        card.year,
                        mt,
                    )
                    .await
                };
                if let Some((tmdb_bg, tmdb_logo)) = art {
                    if let Some(bg) = tmdb_bg {
                        card.backdrop_url = bg;
                    }
                    card.logo_url = tmdb_logo;
                }
            }
            (badge, card)
        }));
    }

    let mut enriched_candidates: Vec<(String, MovieCard)> = Vec::new();
    for h in enrich_handles {
        if let Ok(pair) = h.await {
            enriched_candidates.push(pair);
        }
    }

    let chosen = enriched_candidates
        .iter()
        .find(|(_, c)| c.logo_url.is_some() && !c.backdrop_url.is_empty())
        .or_else(|| enriched_candidates.first())
        .cloned();

    let (hero_badge, hero) = match chosen {
        Some((b, c)) => (b, Some(c)),
        None => ("Mới cập nhật hôm nay".to_string(), clean_latest1.first().cloned()),
    };

    // Rule 6: User Taste Profile & Personalized Row
    let taste_profile = build_taste_profile(watch_history, &catalog_by_slug);
    let personalized_row = curate_personalized_row(
        &all_pool,
        &taste_profile,
        &china_slugs,
        &thai_filter_set,
        hero.as_ref(),
    );

    // Assemble & rank ALL candidate rows (exact web `page.tsx` + `rankHomepageRows` priorities!)
    struct ScoredRow {
        row: HomeRowData,
        country_slug: Option<&'static str>,
        genre_slug: Option<&'static str>,
        priority_boost: f64,
    }

    let mut candidates: Vec<ScoredRow> = Vec::new();
    let mut push_row = |id: &str,
                        title: &str,
                        row_type: &str,
                        movies: Vec<MovieCard>,
                        country_slug: Option<&'static str>,
                        genre_slug: Option<&'static str>,
                        priority_boost: f64| {
        let filtered = if row_type == "top10" {
            movies
        } else {
            exclude_hero(movies, hero.as_ref())
        };
        if !filtered.is_empty() {
            candidates.push(ScoredRow {
                row: HomeRowData {
                    id: id.to_string(),
                    title: title.to_string(),
                    row_type: row_type.to_string(),
                    movies: filtered,
                },
                country_slug,
                genre_slug,
                priority_boost,
            });
        }
    };

    push_row("netflix-series-top10", "Top 10 series tại Việt Nam tuần này", "top10", nf_series, None, None, 10000.0);
    push_row("netflix-films-top10", "Top 10 phim lẻ tại Việt Nam tuần này", "top10", nf_films, None, None, 9800.0);
    push_row("new-updated-1", "Phim mới cập nhật hôm nay", "standard", clean_latest1.clone(), None, None, 9500.0);
    push_row("apple-tv", "Top 10 Apple TV+ Originals", "top10", apple_tv, None, None, 9000.0);
    push_row("hbo-max", "Top 10 HBO & Max Originals", "top10", hbo_max, None, None, 8000.0);
    push_row("disney-plus", "Top 10 Disney+ Universe", "top10", disney_plus, None, None, 7000.0);
    push_row("korea", "Điện ảnh & Series Hàn Quốc được yêu thích", "standard", clean_kr, Some("han-quoc"), None, 6500.0);
    push_row("action", "Phim hành động & Phiêu lưu kịch tính", "standard", clean_action, None, Some("hanh-dong"), 6000.0);
    push_row("vietnam", "Phim điện ảnh Việt Nam mới nhất", "standard", clean_vn, Some("viet-nam"), None, 3500.0);
    push_row("japan", "Phim & Anime Nhật Bản đặc sắc", "standard", clean_jp, Some("nhat-ban"), None, 3000.0);
    push_row("us", "Phim điện ảnh Âu Mỹ bom tấn", "standard", clean_us, Some("au-my"), None, 2500.0);
    push_row("romance", "Phim tình cảm & Lãng mạn", "standard", clean_romance, None, Some("tinh-cam"), 2000.0);
    push_row("horror", "Phim kinh dị & Giật gân rùng rợn", "standard", clean_horror, None, Some("kinh-di"), 1500.0);
    push_row("thai", "Phim Kinh dị Thái Lan chọn lọc", "standard", clean_thai, Some("thai-lan"), Some("kinh-di"), 1000.0);
    push_row("anime", "Thế giới Hoạt hình & Anime đỉnh cao", "standard", clean_anime.iter().take(12).cloned().collect(), None, Some("hoat-hinh"), 800.0);
    push_row("shows", "Chương trình truyền hình & TV Shows", "standard", clean_shows, None, None, 500.0);
    push_row("features", "Phim lẻ chọn lọc nổi bật", "standard", clean_features.iter().take(12).cloned().collect(), None, None, 300.0);
    push_row("new-updated-2", "Danh sách mới cập nhật tiếp theo", "standard", clean_latest2, None, None, 100.0);

    drop(push_row);
    if let Some(p_row) = personalized_row {
        candidates.push(ScoredRow {
            row: p_row,
            country_slug: None,
            genre_slug: None,
            priority_boost: 8500.0,
        });
    }

    let cy = current_year();
    let mut ranked: Vec<(HomeRowData, f64)> = candidates
        .into_iter()
        .map(|c| {
            let mut affinity = 0.0;
            if taste_profile.total_watched > 0 {
                if let Some(cs) = c.country_slug {
                    if let Some(s) = taste_profile.top_countries.get(cs) {
                        affinity += s * 20.0;
                    }
                    if taste_profile.favorite_country.as_deref() == Some(cs) {
                        affinity += 50.0;
                    }
                }
                if let Some(gs) = c.genre_slug {
                    if let Some(s) = taste_profile.top_genres.get(gs) {
                        affinity += s * 18.0;
                    }
                    if taste_profile.favorite_genres.iter().any(|f| f == gs) {
                        affinity += 40.0;
                    }
                }
            }
            let max_yr = c.row.movies.iter().map(|m| m.year).max().unwrap_or(2020);
            let mut recency = ((max_yr - 2020).max(0) * 10) as f64;
            if max_yr >= cy {
                recency += 25.0;
            }
            let badge_count = c.row.movies.iter().filter(|m| m.ribbon.is_some()).count();
            recency += (badge_count * 3) as f64;

            let total = c.priority_boost + affinity * 10.0 + recency;
            (c.row, total)
        })
        .collect();

    ranked.sort_by(|a, b| b.1.partial_cmp(&a.1).unwrap_or(std::cmp::Ordering::Equal));
    let rows: Vec<HomeRowData> = ranked.into_iter().map(|(r, _)| r).collect();

    HomeCatalogResponse {
        hero,
        hero_badge,
        rows,
        newly_updated: clean_latest1,
        series: clean_series,
        single_movies: clean_features,
        anime: clean_anime,
    }
}
