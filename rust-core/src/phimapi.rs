use crate::home_engine::{get_filter_sets, is_chinese_movie, is_disallowed_thai_movie, resolve_movie_ribbon};
use crate::models::{BrowsePageResponse, EpisodeItem, EpisodeServer, MovieCard, MovieDetail};
use regex::Regex;
use reqwest::Client;
use serde_json::Value;
use std::time::Duration;

pub const PHIMAPI_BASE: &str = "https://phimapi.com";
const PHIMIMG_CDN: &str = "https://phimimg.com/";
pub const TMDB_API_KEY: &str = "58dba4066f4f36e49e5e769304442088";

pub fn build_http_client() -> Client {
    Client::builder()
        .timeout(Duration::from_secs(18))
        .user_agent("LixfnetWinUI/1.0 (Windows NT 10.0; Win64; x64)")
        .build()
        .expect("Failed to create HTTP client")
}

fn format_img_url(raw: Option<&str>) -> String {
    let s = raw.unwrap_or("").trim();
    if s.is_empty() {
        return String::new();
    }
    if s.starts_with("http://") || s.starts_with("https://") {
        s.to_string()
    } else {
        format!("{}{}", PHIMIMG_CDN, s.trim_start_matches('/'))
    }
}

fn strip_html(raw: &str) -> String {
    let re = Regex::new(r"<[^>]+>").unwrap();
    let cleaned = re.replace_all(raw, " ");
    cleaned
        .replace("&quot;", "\"")
        .replace("&#039;", "'")
        .replace("&amp;", "&")
        .replace("&nbsp;", " ")
        .split_whitespace()
        .collect::<Vec<_>>()
        .join(" ")
}

fn parse_movie_card(
    v: &Value,
    is_new_added: bool,
    fallback_country: &str,
    fallback_country_slug: &str,
) -> Option<MovieCard> {
    let slug = v.get("slug")?.as_str()?.trim().to_string();
    if slug.is_empty() {
        return None;
    }
    let id = v
        .get("_id")
        .and_then(|x| x.as_str())
        .unwrap_or(&slug)
        .to_string();
    let title = v
        .get("name")
        .and_then(|x| x.as_str())
        .unwrap_or(&slug)
        .trim()
        .to_string();
    let sub_title = v
        .get("origin_name")
        .and_then(|x| x.as_str())
        .unwrap_or("")
        .trim()
        .to_string();
    let raw_type = v.get("type").and_then(|x| x.as_str()).unwrap_or("single");
    let tmdb_obj = v.get("tmdb");
    let tmdb_id = tmdb_obj
        .and_then(|t| t.get("id"))
        .and_then(|x| {
            if let Some(s) = x.as_str() {
                if !s.is_empty() && s != "0" {
                    Some(s.to_string())
                } else {
                    None
                }
            } else if let Some(n) = x.as_i64() {
                if n > 0 {
                    Some(n.to_string())
                } else {
                    None
                }
            } else {
                None
            }
        });
    let tmdb_type = tmdb_obj
        .and_then(|t| t.get("type"))
        .and_then(|x| x.as_str())
        .map(|s| s.to_lowercase())
        .filter(|s| s == "movie" || s == "tv");

    let ep_cur = v
        .get("episode_current")
        .and_then(|x| x.as_str())
        .unwrap_or("Full")
        .to_string();

    let movie_type = if tmdb_type.as_deref() == Some("movie") {
        "movie"
    } else if tmdb_type.as_deref() == Some("tv")
        || raw_type == "series"
        || raw_type == "tvshows"
        || ep_cur.to_lowercase().contains("tập")
    {
        "series"
    } else {
        "movie"
    }
    .to_string();

    let year = v
        .get("year")
        .and_then(|x| x.as_i64().or_else(|| x.as_str().and_then(|s| s.parse().ok())))
        .unwrap_or(0) as i32;

    let quality = v
        .get("quality")
        .and_then(|x| x.as_str())
        .unwrap_or("HD")
        .to_string();
    let lang = v
        .get("lang")
        .and_then(|x| x.as_str())
        .unwrap_or("Vietsub")
        .to_string();

    let poster_url = format_img_url(v.get("poster_url").and_then(|x| x.as_str()));
    let thumb_url = format_img_url(v.get("thumb_url").and_then(|x| x.as_str()));
    let backdrop_url = if !thumb_url.is_empty() {
        thumb_url
    } else {
        poster_url.clone()
    };

    let rating = tmdb_obj
        .and_then(|t| t.get("vote_average"))
        .and_then(|x| x.as_f64())
        .unwrap_or(0.0);

    let genres = v
        .get("category")
        .and_then(|c| c.as_array())
        .map(|arr| {
            arr.iter()
                .filter_map(|g| g.get("name").and_then(|n| n.as_str()).map(|s| s.to_string()))
                .collect()
        })
        .unwrap_or_default();

    let (parsed_country, parsed_country_slug) = v
        .get("country")
        .and_then(|c| c.as_array())
        .and_then(|arr| arr.first())
        .map(|c| {
            let n = c.get("name").and_then(|x| x.as_str()).unwrap_or("").trim().to_string();
            let s = c.get("slug").and_then(|x| x.as_str()).unwrap_or("").trim().to_string();
            (n, s)
        })
        .unwrap_or_else(|| (String::new(), String::new()));

    let country = if !parsed_country.is_empty() {
        parsed_country
    } else {
        fallback_country.to_string()
    };
    let country_slug = if !parsed_country_slug.is_empty() {
        parsed_country_slug
    } else {
        fallback_country_slug.to_string()
    };

    let ribbon = resolve_movie_ribbon(movie_type == "series", year, &ep_cur, is_new_added);

    Some(MovieCard {
        id,
        slug,
        title,
        sub_title,
        movie_type,
        year,
        quality,
        lang,
        episode_current: ep_cur,
        poster_url,
        backdrop_url,
        logo_url: None,
        ribbon,
        tmdb_id,
        tmdb_type,
        rating,
        genres,
        country,
        country_slug,
        rank: None,
        platform: None,
        platform_name: None,
    })
}

pub async fn fetch_list_with_options(
    client: &Client,
    url: String,
    mark_top8_new: bool,
    fallback_country: &str,
    fallback_country_slug: &str,
) -> Vec<MovieCard> {
    let resp = match client.get(&url).send().await {
        Ok(r) if r.status().is_success() => r,
        _ => return Vec::new(),
    };
    let json: Value = match resp.json().await {
        Ok(v) => v,
        Err(_) => return Vec::new(),
    };

    let items_opt = json
        .get("items")
        .and_then(|x| x.as_array())
        .or_else(|| json.get("data").and_then(|d| d.get("items")).and_then(|x| x.as_array()));

    let Some(items) = items_opt else {
        return Vec::new();
    };

    items
        .iter()
        .enumerate()
        .filter_map(|(idx, v)| {
            parse_movie_card(v, mark_top8_new && idx < 8, fallback_country, fallback_country_slug)
        })
        .collect()
}

pub async fn search_movies_with_year(
    client: &Client,
    keyword: &str,
    page: i32,
    year: Option<i32>,
) -> Vec<MovieCard> {
    let encoded = urlencoding::encode(keyword.trim());
    let mut url = format!(
        "{}/v1/api/tim-kiem?keyword={}&page={}&limit=24",
        PHIMAPI_BASE,
        encoded,
        page.max(1)
    );
    if let Some(y) = year {
        if y > 1900 {
            url.push_str(&format!("&year={}", y));
        }
    }
    fetch_list_with_options(client, url, false, "", "").await
}

pub async fn search_movies_raw(client: &Client, keyword: &str, page: i32) -> Vec<MovieCard> {
    search_movies_with_year(client, keyword, page, None).await
}

pub async fn search_movies(client: &Client, keyword: &str, page: i32) -> Vec<MovieCard> {
    let (raw, (_, thai_filter_set)) = tokio::join!(
        search_movies_raw(client, keyword, page),
        get_filter_sets(client),
    );
    raw.into_iter()
        .filter(|m| !is_disallowed_thai_movie(m, &thai_filter_set))
        .collect()
}

/// Paginated browse API matching web `Series`, `Phim`, `Mới & Phổ biến`, and `Duyệt tìm theo ngôn ngữ`!
pub async fn browse_movies(
    client: &Client,
    filter_type: &str,
    slug: &str,
    page: i32,
) -> BrowsePageResponse {
    let pg = page.max(1);
    let clean_slug = slug.trim();
    // Map web shorthand `my` -> PhimAPI's `au-my`
    let api_slug = if filter_type == "country" && clean_slug == "my" {
        "au-my"
    } else {
        clean_slug
    };

    let url = match filter_type {
        "category" => format!("{}/v1/api/danh-sach/{}?page={}&limit=24", PHIMAPI_BASE, api_slug, pg),
        "country" => format!("{}/v1/api/quoc-gia/{}?page={}&limit=24", PHIMAPI_BASE, api_slug, pg),
        "genre" => format!("{}/v1/api/the-loai/{}?page={}&limit=24", PHIMAPI_BASE, api_slug, pg),
        "latest" => format!("{}/danh-sach/phim-moi-cap-nhat-v3?page={}", PHIMAPI_BASE, pg),
        _ => format!("{}/v1/api/danh-sach/phim-bo?page={}&limit=24", PHIMAPI_BASE, pg),
    };

    let (resp_res, (china_slugs, thai_filter_set)) = tokio::join!(
        client.get(&url).send(),
        get_filter_sets(client),
    );

    let Ok(resp) = resp_res else {
        return BrowsePageResponse { items: Vec::new(), page: pg, total_pages: 1, total_items: 0 };
    };
    if !resp.status().is_success() {
        return BrowsePageResponse { items: Vec::new(), page: pg, total_pages: 1, total_items: 0 };
    }
    let Ok(json) = resp.json::<Value>().await else {
        return BrowsePageResponse { items: Vec::new(), page: pg, total_pages: 1, total_items: 0 };
    };

    let pagination = json
        .get("pagination")
        .or_else(|| json.get("data").and_then(|d| d.get("params")).and_then(|p| p.get("pagination")));
    let total_pages = pagination
        .and_then(|p| p.get("totalPages"))
        .and_then(|x| x.as_i64())
        .unwrap_or(1)
        .max(1) as i32;
    let total_items = pagination
        .and_then(|p| p.get("totalItems"))
        .and_then(|x| x.as_i64())
        .unwrap_or(0) as i32;

    let raw_items = json
        .get("items")
        .and_then(|x| x.as_array())
        .or_else(|| json.get("data").and_then(|d| d.get("items")).and_then(|x| x.as_array()));

    let Some(arr) = raw_items else {
        return BrowsePageResponse { items: Vec::new(), page: pg, total_pages, total_items };
    };

    let allow_china = filter_type == "country" && api_slug == "trung-quoc";
    let fallback_country_slug = if filter_type == "country" { api_slug } else { "" };

    let mut seen = std::collections::HashSet::new();
    let mut items = Vec::new();
    for (idx, v) in arr.iter().enumerate() {
        let Some(card) = parse_movie_card(v, filter_type == "latest" && pg == 1 && idx < 8, "", fallback_country_slug) else {
            continue;
        };
        if !seen.insert(card.slug.clone()) {
            continue;
        }
        if !allow_china && is_chinese_movie(&card, &china_slugs) {
            continue;
        }
        if is_disallowed_thai_movie(&card, &thai_filter_set) {
            continue;
        }
        items.push(card);
    }

    BrowsePageResponse {
        items,
        page: pg,
        total_pages,
        total_items,
    }
}

struct ExpectedMovie {
    primary_slug: String,
    title: String,
    sub_title: String,
    tmdb_id: Option<String>,
    movie_type: Option<String>,
    year: i32,
    strict: bool,
}

fn parse_expected_slug(raw: &str) -> ExpectedMovie {
    let parts: Vec<&str> = raw.trim().split("||").collect();
    if parts.len() >= 6 {
        let tid = parts[3].trim();
        let mt = parts[4].trim();
        ExpectedMovie {
            primary_slug: parts[0].trim().to_string(),
            title: parts[1].trim().to_string(),
            sub_title: parts[2].trim().to_string(),
            tmdb_id: if tid.is_empty() || tid == "0" {
                None
            } else {
                Some(tid.to_string())
            },
            movie_type: if mt.is_empty() {
                None
            } else {
                Some(mt.to_string())
            },
            year: parts[5].trim().parse::<i32>().unwrap_or(0),
            strict: true,
        }
    } else if parts.len() >= 2 {
        ExpectedMovie {
            primary_slug: parts[0].trim().to_string(),
            title: parts[1].trim().to_string(),
            sub_title: parts[1].trim().to_string(),
            tmdb_id: None,
            movie_type: None,
            year: 0,
            strict: false,
        }
    } else {
        ExpectedMovie {
            primary_slug: raw.trim().to_string(),
            title: String::new(),
            sub_title: String::new(),
            tmdb_id: None,
            movie_type: None,
            year: 0,
            strict: false,
        }
    }
}

fn to_kebab_slug(input: &str) -> String {
    let norm = crate::home_engine::normalize_vn(input);
    norm.split_whitespace().collect::<Vec<_>>().join("-")
}

fn strip_season_suffix(norm: &str) -> String {
    let re = Regex::new(r"\b(phan|season|mua|part|tap)\s*\d+.*$").unwrap();
    re.replace(norm, "").trim().to_string()
}

fn titles_strictly_match(
    exp_title_norm: &str,
    exp_sub_norm: &str,
    cand_title_norm: &str,
    cand_sub_norm: &str,
    is_series: bool,
) -> Option<i32> {
    let c_titles = [
        cand_title_norm.to_string(),
        cand_sub_norm.to_string(),
        if is_series {
            strip_season_suffix(cand_title_norm)
        } else {
            String::new()
        },
        if is_series {
            strip_season_suffix(cand_sub_norm)
        } else {
            String::new()
        },
    ];
    let e_titles: Vec<&str> = [exp_title_norm, exp_sub_norm]
        .into_iter()
        .filter(|s| !s.is_empty())
        .collect();

    if e_titles.is_empty() {
        return Some(100);
    }

    // 1. Exact title + subtitle double match
    if !exp_title_norm.is_empty()
        && !exp_sub_norm.is_empty()
        && (cand_title_norm == exp_title_norm || (is_series && strip_season_suffix(cand_title_norm) == exp_title_norm))
        && (cand_sub_norm == exp_sub_norm || (is_series && strip_season_suffix(cand_sub_norm) == exp_sub_norm))
    {
        return Some(700);
    }

    // 2. Exact match on either Vietnamese title or original subtitle
    for e in &e_titles {
        for c in &c_titles {
            if !c.is_empty() && c == e {
                // Extra guard for ultra-short 1-word titles (like "mai"):
                // If expected title == expected sub_title ("mai" / "mai") AND candidate has a DIFFERENT longer subtitle
                // (e.g. "mai a mother s rage"), reject!
                if e.len() <= 4 && !cand_sub_norm.is_empty() && !exp_sub_norm.is_empty() {
                    let cs_base = if is_series {
                        strip_season_suffix(cand_sub_norm)
                    } else {
                        cand_sub_norm.to_string()
                    };
                    if cs_base != exp_sub_norm && cand_title_norm != exp_sub_norm {
                        continue;
                    }
                }
                return Some(500);
            }
        }
    }

    // 3. Multi-word token overlap (ONLY for multi-word titles >= 2 tokens & >= 7 chars so short words NEVER false-match!)
    for e in &e_titles {
        let e_tokens: Vec<&str> = e.split_whitespace().collect();
        if e_tokens.len() < 2 || e.len() < 7 {
            continue;
        }
        for c in &c_titles {
            if c.is_empty() {
                continue;
            }
            let c_tokens: Vec<&str> = c.split_whitespace().collect();
            if c_tokens.is_empty() {
                continue;
            }
            let common = e_tokens.iter().filter(|t| c_tokens.contains(t)).count();
            let e_cov = common as f64 / e_tokens.len() as f64;
            let c_cov = common as f64 / c_tokens.len() as f64;
            if e_cov >= 0.75 && c_cov >= 0.65 {
                return Some(250 + ((e_cov + c_cov) * 80.0) as i32);
            }
        }
    }

    None
}

fn score_movie_candidate(card: &MovieCard, exp: &ExpectedMovie) -> Option<i32> {
    let mut score: i32 = 0;

    // Rule A: Strict media type match (movie vs series)
    let is_series = match exp.movie_type.as_deref() {
        Some("movie") => {
            if card.movie_type == "series" {
                return None;
            }
            false
        }
        Some("series") => {
            if card.movie_type == "movie" {
                return None;
            }
            true
        }
        _ => card.movie_type == "series",
    };

    // Rule B: Strict TMDB ID cross-check
    let mut tmdb_exact = false;
    if let (Some(ref et), Some(ref ct)) = (&exp.tmdb_id, &card.tmdb_id) {
        if !et.is_empty() && !ct.is_empty() {
            if et != ct {
                return None;
            }
            tmdb_exact = true;
            score += 2500;
        }
    }

    // Rule C: Strict release year validation
    if exp.year > 0 && card.year > 0 {
        let diff = (exp.year - card.year).abs();
        let max_diff = if is_series { 10 } else { 1 };
        if diff > max_diff && !tmdb_exact {
            return None;
        }
        score += match diff {
            0 => 350,
            1 => 150,
            d => (80 - d * 8).max(0),
        };
    }

    // Rule D: Title / Subtitle verification (mandatory unless TMDB ID already matched identically!)
    let exp_t = crate::home_engine::normalize_vn(&exp.title);
    let exp_s = crate::home_engine::normalize_vn(&exp.sub_title);
    let cand_t = crate::home_engine::normalize_vn(&card.title);
    let cand_s = crate::home_engine::normalize_vn(&card.sub_title);

    match titles_strictly_match(&exp_t, &exp_s, &cand_t, &cand_s, is_series) {
        Some(ts) => score += ts,
        None if tmdb_exact => {}
        None => return None,
    }

    Some(score)
}

async fn try_fetch_phim_json(client: &Client, slug: &str) -> Option<(Value, MovieCard)> {
    let clean = slug.trim();
    if clean.is_empty() || clean == "lookup" {
        return None;
    }
    let url = format!("{}/phim/{}", PHIMAPI_BASE, urlencoding::encode(clean));
    let resp = client.get(&url).send().await.ok()?;
    if !resp.status().is_success() {
        return None;
    }
    let v: Value = resp.json().await.ok()?;
    let m = v.get("movie")?;
    let card = parse_movie_card(m, false, "", "")?;
    Some((v, card))
}

pub async fn fetch_movie_detail(client: &Client, slug: &str) -> Result<MovieDetail, String> {
    let exp = parse_expected_slug(slug);
    let mut json_opt: Option<Value> = None;

    // 1. Direct slug probes (try primary slug, kebab title slug, and `{slug}-{year}` for exact year matches like `mai-2024`!)
    let mut direct_slugs: Vec<String> = Vec::new();
    let mut push_slug = |s: String| {
        if !s.is_empty() && s != "lookup" && !direct_slugs.iter().any(|x| x == &s) {
            direct_slugs.push(s);
        }
    };

    if !exp.primary_slug.is_empty() && exp.primary_slug != "lookup" {
        push_slug(exp.primary_slug.clone());
        if exp.year > 1900 && !exp.primary_slug.ends_with(&format!("-{}", exp.year)) {
            push_slug(format!("{}-{}", exp.primary_slug, exp.year));
        }
    }
    if exp.strict {
        let tk = to_kebab_slug(&exp.title);
        if !tk.is_empty() {
            push_slug(tk.clone());
            if exp.year > 1900 && !tk.ends_with(&format!("-{}", exp.year)) {
                push_slug(format!("{}-{}", tk, exp.year));
            }
        }
        let sk = to_kebab_slug(&exp.sub_title);
        if !sk.is_empty() && exp.sub_title.is_ascii() {
            push_slug(sk.clone());
            if exp.year > 1900 && !sk.ends_with(&format!("-{}", exp.year)) {
                push_slug(format!("{}-{}", sk, exp.year));
            }
        }
    }

    for cand_slug in &direct_slugs {
        if let Some((v, card)) = try_fetch_phim_json(client, cand_slug).await {
            if !exp.strict || score_movie_candidate(&card, &exp).is_some() {
                json_opt = Some(v);
                break;
            }
        }
    }

    // 2. Multi-query PhimAPI Search (with `&year=` when applicable) + Strict Candidate Scoring!
    if json_opt.is_none() {
        let mut search_tasks: Vec<(String, Option<i32>)> = Vec::new();
        let year_hint = if exp.year > 1900 && exp.movie_type.as_deref() == Some("movie") {
            Some(exp.year)
        } else {
            None
        };

        let mut push_q = |q: &str, yr: Option<i32>| {
            let trimmed = q.trim();
            if trimmed.is_empty() {
                return;
            }
            if !search_tasks
                .iter()
                .any(|(eq, ey)| eq.eq_ignore_ascii_case(trimmed) && *ey == yr)
            {
                search_tasks.push((trimmed.to_string(), yr));
            }
        };

        if !exp.sub_title.is_empty() && exp.sub_title.is_ascii() {
            if let Some(y) = year_hint {
                push_q(&exp.sub_title, Some(y));
            }
            push_q(&exp.sub_title, None);
        }
        if !exp.title.is_empty() {
            if let Some(y) = year_hint {
                push_q(&exp.title, Some(y));
            }
            push_q(&exp.title, None);
        }
        drop(push_q);
        if search_tasks.is_empty() && !exp.primary_slug.is_empty() && exp.primary_slug != "lookup" {
            search_tasks.push((exp.primary_slug.replace('-', " "), None));
        }

        // Run up to 3 searches concurrently
        let mut all_candidates: Vec<MovieCard> = Vec::new();
        let mut seen_slugs = std::collections::HashSet::new();
        let mut handles = Vec::new();
        for (q, yr) in search_tasks.into_iter().take(3) {
            let c = client.clone();
            handles.push(tokio::spawn(async move {
                search_movies_with_year(&c, &q, 1, yr).await
            }));
        }
        for h in handles {
            if let Ok(list) = h.await {
                for item in list {
                    if seen_slugs.insert(item.slug.clone()) {
                        all_candidates.push(item);
                    }
                }
            }
        }

        let mut scored: Vec<(MovieCard, i32)> = all_candidates
            .into_iter()
            .filter_map(|cand| {
                if exp.strict {
                    score_movie_candidate(&cand, &exp).map(|sc| (cand, sc))
                } else {
                    // Legacy non-strict fallback: still require title overlap so we don't pick unrelated results
                    let sc = score_movie_candidate(&cand, &exp)?;
                    Some((cand, sc))
                }
            })
            .collect();
        scored.sort_by(|a, b| b.1.cmp(&a.1));

        for (best, _) in scored.into_iter().take(2) {
            if let Some((v2, full_card)) = try_fetch_phim_json(client, &best.slug).await {
                if !exp.strict || score_movie_candidate(&full_card, &exp).is_some() {
                    json_opt = Some(v2);
                    break;
                }
            }
        }
    }

    let display_name = if !exp.title.is_empty() {
        exp.title.as_str()
    } else if !exp.sub_title.is_empty() {
        exp.sub_title.as_str()
    } else {
        exp.primary_slug.as_str()
    };

    let json = json_opt.ok_or_else(|| {
        format!(
            "Phim \"{}\" hiện chưa có bản phát khớp trên nguồn PhimAPI.",
            display_name
        )
    })?;

    let m = json
        .get("movie")
        .ok_or_else(|| "Không tìm thấy dữ liệu phim".to_string())?;

    let mut card = parse_movie_card(m, false, "", "").ok_or_else(|| "Dữ liệu phim không hợp lệ".to_string())?;
    // Preserve verified TMDB ID from Top 10 metadata if PhimAPI omitted it (e.g. `mai-2024` has empty tmdb.id!)
    if card.tmdb_id.is_none() {
        if let Some(ref etid) = exp.tmdb_id {
            card.tmdb_id = Some(etid.clone());
        }
    }
    if card.tmdb_type.is_none() {
        if let Some(ref emt) = exp.movie_type {
            card.tmdb_type = Some(if emt == "series" { "tv".to_string() } else { "movie".to_string() });
        }
    }

    let description = strip_html(m.get("content").and_then(|x| x.as_str()).unwrap_or(""));
    let mut duration = m
        .get("time")
        .and_then(|x| x.as_str())
        .unwrap_or("")
        .trim()
        .to_string();
    if duration == "0 phút" || duration == "?" || duration.eq_ignore_ascii_case("undefined") || duration.eq_ignore_ascii_case("n/a") {
        duration.clear();
    }
    let phimapi_season = m
        .get("tmdb")
        .and_then(|t| t.get("season"))
        .and_then(|x| x.as_i64().or_else(|| x.as_str().and_then(|s| s.parse().ok())))
        .filter(|&n| n > 0)
        .map(|n| n as i32);
    let episode_total = m
        .get("episode_total")
        .and_then(|x| x.as_str())
        .unwrap_or("1")
        .to_string();
    let directors: Vec<String> = m
        .get("director")
        .and_then(|x| x.as_array())
        .map(|arr| {
            arr.iter()
                .filter_map(|v| v.as_str().map(|s| s.trim().to_string()))
                .filter(|s| !s.is_empty())
                .collect()
        })
        .unwrap_or_default();
    let actors: Vec<String> = m
        .get("actor")
        .and_then(|x| x.as_array())
        .map(|arr| {
            arr.iter()
                .filter_map(|v| v.as_str().map(|s| s.trim().to_string()))
                .filter(|s| !s.is_empty())
                .collect()
        })
        .unwrap_or_default();
    let country = m
        .get("country")
        .and_then(|x| x.as_array())
        .and_then(|arr| arr.first())
        .and_then(|c| c.get("name"))
        .and_then(|n| n.as_str())
        .unwrap_or("")
        .to_string();

    let mut servers: Vec<EpisodeServer> = Vec::new();
    if let Some(ep_arr) = json.get("episodes").and_then(|e| e.as_array()) {
        for srv in ep_arr {
            let server_name = srv
                .get("server_name")
                .and_then(|x| x.as_str())
                .unwrap_or("Vietsub")
                .trim()
                .to_string();
            let mut items = Vec::new();
            if let Some(sd) = srv.get("server_data").and_then(|x| x.as_array()) {
                for ep in sd {
                    let name = ep
                        .get("name")
                        .and_then(|x| x.as_str())
                        .unwrap_or("Full")
                        .trim()
                        .to_string();
                    let ep_slug = ep
                        .get("slug")
                        .and_then(|x| x.as_str())
                        .unwrap_or(&name)
                        .to_string();
                    let embed_url = ep
                        .get("link_embed")
                        .and_then(|x| x.as_str())
                        .unwrap_or("")
                        .trim()
                        .to_string();
                    let mut m3u8_url = ep
                        .get("link_m3u8")
                        .and_then(|x| x.as_str())
                        .unwrap_or("")
                        .trim()
                        .to_string();
                    // Fallback: extract direct M3U8 URL from PhimAPI embed player `?url=https://...m3u8` if link_m3u8 is empty
                    if m3u8_url.is_empty() && !embed_url.is_empty() {
                        if let Some(q) = embed_url.split_once("url=").map(|x| x.1) {
                            let raw_u = q.split('&').next().unwrap_or("");
                            if let Ok(decoded) = urlencoding::decode(raw_u) {
                                if decoded.contains(".m3u8") {
                                    m3u8_url = decoded.into_owned();
                                }
                            }
                        }
                    }
                    if !m3u8_url.is_empty() || !embed_url.is_empty() {
                        items.push(EpisodeItem {
                            name,
                            slug: ep_slug,
                            m3u8_url,
                            embed_url,
                            runtime_minutes: None,
                            still_url: None,
                            episode_title: None,
                        });
                    }
                }
            }
            if !items.is_empty() {
                servers.push(EpisodeServer { server_name, items });
            }
        }
    }

    // Cross-verify high-res backdrop, transparent logo, AND real TMDB movie/per-episode runtimes + stills!
    let mut backdrop_url = card.backdrop_url;
    let mut logo_url: Option<String> = None;
    let media_type = card
        .tmdb_type
        .as_deref()
        .unwrap_or(if card.movie_type == "series" { "tv" } else { "movie" });

    let season_num = phimapi_season.unwrap_or_else(|| detect_season_number(&card.title, &card.sub_title));
    let mut resolved_tmdb_id = card.tmdb_id.clone();

    if resolved_tmdb_id.is_none() {
        resolved_tmdb_id = find_tmdb_id_by_title(
            client,
            &card.title,
            &card.sub_title,
            card.year,
            media_type,
        )
        .await;
    }

    if let Some(ref tid) = resolved_tmdb_id {
        if media_type == "tv" {
            let (meta_opt, ep_map) = tokio::join!(
                fetch_tmdb_detail_meta(client, tid, "tv"),
                fetch_tmdb_season_episodes(client, tid, season_num),
            );
            if let Some(meta) = meta_opt {
                if let Some(bg) = meta.backdrop_url {
                    backdrop_url = bg;
                }
                if meta.logo_url.is_some() {
                    logo_url = meta.logo_url;
                }
                if let Some(rt) = meta.runtime_minutes {
                    duration = format!("{} phút/tập", rt);
                }
            }
            if !ep_map.is_empty() {
                let mut valid_runtimes: Vec<i32> = Vec::new();
                for srv in &mut servers {
                    for (idx, ep) in srv.items.iter_mut().enumerate() {
                        let ep_num = parse_episode_number(&ep.name).unwrap_or((idx + 1) as i32);
                        if let Some(info) = ep_map.get(&ep_num) {
                            ep.runtime_minutes = info.runtime_minutes;
                            ep.still_url = info.still_url.clone();
                            ep.episode_title = info.episode_title.clone();
                            if let Some(rt) = info.runtime_minutes {
                                if rt > 0 {
                                    valid_runtimes.push(rt);
                                }
                            }
                        }
                    }
                }
                if !valid_runtimes.is_empty() {
                    let avg = (valid_runtimes.iter().map(|&x| x as i64).sum::<i64>() as f64
                        / valid_runtimes.len() as f64)
                        .round() as i32;
                    let min_rt = *valid_runtimes.iter().min().unwrap_or(&avg);
                    let max_rt = *valid_runtimes.iter().max().unwrap_or(&avg);
                    duration = if max_rt - min_rt <= 2 {
                        format!("{} phút/tập", avg)
                    } else {
                        format!("~{} phút/tập", avg)
                    };
                }
            }
        } else if let Some(meta) = fetch_tmdb_detail_meta(client, tid, "movie").await {
            if let Some(bg) = meta.backdrop_url {
                backdrop_url = bg;
            }
            if meta.logo_url.is_some() {
                logo_url = meta.logo_url;
            }
            if let Some(rt) = meta.runtime_minutes {
                duration = format_minutes_vn(rt);
                for srv in &mut servers {
                    for ep in &mut srv.items {
                        ep.runtime_minutes = Some(rt);
                    }
                }
            }
        }
    }

    if card.tmdb_id.is_none() {
        card.tmdb_id = resolved_tmdb_id;
    }

    Ok(MovieDetail {
        id: card.id,
        slug: card.slug,
        title: card.title,
        sub_title: card.sub_title,
        movie_type: card.movie_type,
        year: card.year,
        quality: card.quality,
        lang: card.lang,
        duration,
        episode_current: card.episode_current,
        episode_total,
        description,
        poster_url: card.poster_url,
        backdrop_url,
        logo_url,
        genres: card.genres,
        directors,
        actors,
        country,
        tmdb_id: card.tmdb_id,
        tmdb_type: card.tmdb_type,
        rating: card.rating,
        servers,
    })
}

struct TmdbDetailMeta {
    backdrop_url: Option<String>,
    logo_url: Option<String>,
    runtime_minutes: Option<i32>,
}

struct TmdbEpisodeMeta {
    runtime_minutes: Option<i32>,
    still_url: Option<String>,
    episode_title: Option<String>,
}

fn format_minutes_vn(minutes: i32) -> String {
    if minutes >= 60 {
        format!("{}g {:02}p", minutes / 60, minutes % 60)
    } else {
        format!("{} phút", minutes)
    }
}

fn detect_season_number(title: &str, sub_title: &str) -> i32 {
    let combined = crate::home_engine::normalize_vn(&format!("{} {}", title, sub_title));
    let re = Regex::new(r"\b(?:phan|season|mua|part)\s*(\d+)\b").unwrap();
    if let Some(caps) = re.captures(&combined) {
        if let Some(n) = caps.get(1).and_then(|m| m.as_str().parse::<i32>().ok()) {
            if (1..=30).contains(&n) {
                return n;
            }
        }
    }
    1
}

fn parse_episode_number(ep_name: &str) -> Option<i32> {
    let digits: String = ep_name.chars().filter(|c| c.is_ascii_digit()).collect();
    if digits.is_empty() {
        return None;
    }
    digits.parse::<i32>().ok().filter(|&n| n > 0)
}

async fn fetch_tmdb_detail_meta(
    client: &Client,
    tmdb_id: &str,
    media_type: &str,
) -> Option<TmdbDetailMeta> {
    let url = format!(
        "https://api.themoviedb.org/3/{}/{}?api_key={}&language=vi-VN&append_to_response=images&include_image_language=vi,en,null,ko,ja",
        media_type, tmdb_id, TMDB_API_KEY
    );
    let resp = client.get(&url).send().await.ok()?;
    if !resp.status().is_success() {
        return None;
    }
    let json: Value = resp.json().await.ok()?;

    let backdrop_url = json
        .get("backdrop_path")
        .and_then(|x| x.as_str())
        .map(|p| format!("https://image.tmdb.org/t/p/w1280{}", p));

    let logo_url = json
        .get("images")
        .and_then(|i| i.get("logos"))
        .and_then(|l| l.as_array())
        .and_then(|logos| {
            let mut best: Option<&Value> = None;
            let mut best_score: f64 = -1.0;
            for item in logos {
                let path = item.get("file_path").and_then(|x| x.as_str()).unwrap_or("");
                if path.is_empty() || path.ends_with(".svg") {
                    continue;
                }
                let lang = item.get("iso_639_1").and_then(|x| x.as_str()).unwrap_or("");
                let lang_score: f64 = match lang {
                    "vi" => 50.0,
                    "en" => 40.0,
                    "" => 30.0,
                    "ko" | "ja" => 20.0,
                    _ => 10.0,
                };
                let votes = item.get("vote_count").and_then(|x| x.as_f64()).unwrap_or(0.0).min(10.0);
                let score = lang_score + votes * 0.5;
                if score > best_score {
                    best_score = score;
                    best = Some(item);
                }
            }
            best.and_then(|b| b.get("file_path"))
                .and_then(|p| p.as_str())
                .map(|p| format!("https://image.tmdb.org/t/p/w500{}", p))
        });

    let runtime_minutes = if media_type == "movie" {
        json.get("runtime")
            .and_then(|x| x.as_i64())
            .filter(|&n| n > 0 && n < 600)
            .map(|n| n as i32)
    } else {
        json.get("episode_run_time")
            .and_then(|x| x.as_array())
            .and_then(|arr| arr.first())
            .and_then(|x| x.as_i64())
            .filter(|&n| n > 0 && n < 300)
            .map(|n| n as i32)
    };

    Some(TmdbDetailMeta {
        backdrop_url,
        logo_url,
        runtime_minutes,
    })
}

async fn fetch_tmdb_season_episodes(
    client: &Client,
    tmdb_id: &str,
    season_num: i32,
) -> std::collections::HashMap<i32, TmdbEpisodeMeta> {
    let mut map = std::collections::HashMap::new();
    let url = format!(
        "https://api.themoviedb.org/3/tv/{}/season/{}?api_key={}&language=vi-VN",
        tmdb_id, season_num, TMDB_API_KEY
    );
    let resp = match client.get(&url).send().await {
        Ok(r) if r.status().is_success() => r,
        _ => return map,
    };
    let json: Value = match resp.json().await {
        Ok(v) => v,
        Err(_) => return map,
    };
    let Some(eps) = json.get("episodes").and_then(|e| e.as_array()) else {
        return map;
    };

    for ep in eps {
        let Some(num) = ep.get("episode_number").and_then(|x| x.as_i64()).map(|n| n as i32) else {
            continue;
        };
        let runtime_minutes = ep
            .get("runtime")
            .and_then(|x| x.as_i64())
            .filter(|&n| n > 0 && n < 400)
            .map(|n| n as i32);
        let still_url = ep
            .get("still_path")
            .and_then(|x| x.as_str())
            .filter(|s| !s.is_empty())
            .map(|p| format!("https://image.tmdb.org/t/p/w300{}", p));
        let raw_title = ep
            .get("name")
            .and_then(|x| x.as_str())
            .unwrap_or("")
            .trim();
        let norm_ep_title = crate::home_engine::normalize_vn(raw_title);
        let is_generic = norm_ep_title.is_empty()
            || norm_ep_title == format!("episode {}", num)
            || norm_ep_title == format!("tap {}", num)
            || norm_ep_title == format!("tap {:02}", num);
        let episode_title = if is_generic {
            None
        } else {
            Some(raw_title.to_string())
        };
        map.insert(
            num,
            TmdbEpisodeMeta {
                runtime_minutes,
                still_url,
                episode_title,
            },
        );
    }
    map
}

pub async fn fetch_tmdb_artwork(
    client: &Client,
    tmdb_id: &str,
    media_type: &str,
) -> Option<(Option<String>, Option<String>)> {
    let meta = fetch_tmdb_detail_meta(client, tmdb_id, media_type).await?;
    Some((meta.backdrop_url, meta.logo_url))
}

async fn find_tmdb_id_by_title(
    client: &Client,
    title: &str,
    sub_title: &str,
    year: i32,
    media_type: &str,
) -> Option<String> {
    let query = if !sub_title.trim().is_empty() {
        sub_title.trim()
    } else {
        title.trim()
    };
    if query.is_empty() {
        return None;
    }

    let endpoint = if media_type == "tv" { "tv" } else { "movie" };
    let url = format!(
        "https://api.themoviedb.org/3/search/{}?api_key={}&query={}&language=vi-VN&page=1",
        endpoint,
        TMDB_API_KEY,
        urlencoding::encode(query)
    );
    let resp = client.get(&url).send().await.ok()?;
    if !resp.status().is_success() {
        return None;
    }
    let json: Value = resp.json().await.ok()?;
    let results = json.get("results").and_then(|r| r.as_array())?;

    let norm_t = crate::home_engine::normalize_vn(title);
    let norm_s = crate::home_engine::normalize_vn(sub_title);
    let max_year_diff = if endpoint == "tv" { 10 } else { 1 };

    let matched = results.iter().find(|cand| {
        let c_title = cand
            .get("title")
            .or_else(|| cand.get("name"))
            .and_then(|x| x.as_str())
            .map(crate::home_engine::normalize_vn)
            .unwrap_or_default();
        let c_orig = cand
            .get("original_title")
            .or_else(|| cand.get("original_name"))
            .and_then(|x| x.as_str())
            .map(crate::home_engine::normalize_vn)
            .unwrap_or_default();

        let date = cand
            .get("release_date")
            .or_else(|| cand.get("first_air_date"))
            .and_then(|x| x.as_str())
            .unwrap_or("");
        let c_year: i32 = date.get(0..4).and_then(|s| s.parse().ok()).unwrap_or(0);
        if year > 0 && c_year > 0 && (year - c_year).abs() > max_year_diff {
            return false;
        }

        (!norm_s.is_empty() && (norm_s == c_orig || norm_s == c_title))
            || (!norm_t.is_empty() && (norm_t == c_title || norm_t == c_orig))
    })?;

    matched.get("id").and_then(|x| x.as_i64()).map(|id| id.to_string())
}

pub async fn search_tmdb_artwork_by_title(
    client: &Client,
    title: &str,
    sub_title: &str,
    year: i32,
    media_type: &str,
) -> Option<(Option<String>, Option<String>)> {
    let endpoint = if media_type == "tv" { "tv" } else { "movie" };
    let tid = find_tmdb_id_by_title(client, title, sub_title, year, endpoint).await?;
    fetch_tmdb_artwork(client, &tid, endpoint).await
}
