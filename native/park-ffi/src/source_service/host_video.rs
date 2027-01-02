use super::*;
use serde_json::Value;

/// 桌面插件宿主已完成一次 videos 调用。授权来自同一运行实例的清单。
#[uniffi::export]
pub fn open_host_video(
    source: String,
    manifest: String,
    entries: String,
    cache_directory: String,
    proxy: Box<dyn crate::SystemProxyResolver>,
    system_roots: Vec<Vec<u8>>,
    site_dns_fallback: bool,
    browser: Box<dyn SourceBrowser>,
    request: Arc<Request>,
) -> Result<Arc<PlaybackSession>> {
    let lines = host_lines(
        source,
        manifest,
        entries,
        cache_directory,
        proxy,
        system_roots,
        site_dns_fallback,
        browser,
        None,
        false,
        &request,
    )?;
    let selected = preferred_line(&lines.grant).ok_or(SourceFailure::Unsupported)?;
    lines.play(
        i32::try_from(selected).map_err(|_| SourceFailure::Unsupported)?,
        request,
    )
}

pub(super) fn preferred_line(lines: &[VideoSource]) -> Option<usize> {
    lines.iter().position(|line| line.preferred).or_else(|| {
        lines
            .iter()
            .enumerate()
            .max_by_key(|(i, line)| (line.quality, std::cmp::Reverse(*i)))
            .map(|(index, _)| index)
    })
}

/// Keep the original grant indices for playback, recording and download. Only
/// HLS entries with the same label and resolution are interchangeable mirrors.
#[cfg(target_os = "windows")]
#[derive(Record)]
pub struct HostVideoLine {
    pub label: String,
    pub quality: u32,
    pub preferred: bool,
    pub indices: Vec<u32>,
}

#[cfg(target_os = "windows")]
#[uniffi::export]
impl VideoLines {
    pub fn host_options(&self) -> Vec<HostVideoLine> {
        let preferred = preferred_line(&self.grant);
        let mut mirrors = std::collections::HashMap::new();
        let mut choices: Vec<HostVideoLine> = Vec::new();
        for (index, line) in self.grant.iter().enumerate() {
            let slot = if line.hls {
                *mirrors
                    .entry((&line.label, line.quality))
                    .or_insert(choices.len())
            } else {
                choices.len()
            };
            if slot == choices.len() {
                choices.push(HostVideoLine {
                    label: line.label.clone(),
                    quality: line.quality,
                    preferred: false,
                    indices: Vec::new(),
                });
            }
            let choice = &mut choices[slot];
            choice.preferred |= preferred == Some(index);
            choice.indices.push(index as u32);
        }
        choices
    }
}

/// 对应 Windows 插件本次 videos(work, episode) 调用；不将带授权的线路地址交给界面。
#[cfg(target_os = "windows")]
#[uniffi::export]
pub fn host_episode_lines(
    key: ChapterKey,
    manifest: String,
    entries: String,
    cache_directory: String,
    proxy: Box<dyn crate::SystemProxyResolver>,
    system_roots: Vec<Vec<u8>>,
    site_dns_fallback: bool,
    browser: Box<dyn SourceBrowser>,
    request: Arc<Request>,
) -> Result<Arc<VideoLines>> {
    if key.work_id.is_empty() || key.chapter_id.is_empty() {
        return Err(SourceFailure::Unsupported);
    }
    host_lines(
        key.source,
        manifest,
        entries,
        cache_directory,
        proxy,
        system_roots,
        site_dns_fallback,
        browser,
        Some((key.work_id, key.chapter_id)),
        false,
        &request,
    )
}

pub(super) fn host_lines(
    source: String,
    manifest: String,
    entries: String,
    cache_directory: String,
    proxy: Box<dyn crate::SystemProxyResolver>,
    system_roots: Vec<Vec<u8>>,
    site_dns_fallback: bool,
    browser: Box<dyn SourceBrowser>,
    episode: Option<(String, String)>,
    require_live: bool,
    request: &Request,
) -> Result<Arc<VideoLines>> {
    if manifest.len() > 2 * 1024 * 1024 || entries.len() > 2 * 1024 * 1024 {
        return Err(SourceFailure::Unsupported);
    }
    let manifest: Value =
        serde_json::from_str(&manifest).map_err(|_| SourceFailure::Unsupported)?;
    let entries: Value = serde_json::from_str(&entries).map_err(|_| SourceFailure::Unsupported)?;
    if manifest["key"].as_str() != Some(&source) {
        return Err(SourceFailure::Unsupported);
    }
    let live = manifest["type"] == "video" && manifest["category"] == "live";
    if episode.is_some() && live {
        return Err(SourceFailure::Unsupported);
    }
    if require_live && (!live || manifest["capabilities"]["videos"] != true) {
        return Err(SourceFailure::Unsupported);
    }
    let sessions = Arc::new(Sessions::new(std::path::Path::new(&cache_directory)));
    let media = (manifest["media"]["mode"] == "browser").then(|| {
        Arc::new(BrowserMediaBridge {
            browser: Arc::new(BrowserTransportBridge(Arc::from(browser))),
            sessions: sessions.clone(),
        }) as Arc<dyn park_media::BrowserFetcher>
    });
    let host = RouteHost::open_with_browser(cache_directory, sessions, proxy, system_roots, media)?;
    host.transport.set_site_dns_fallback(site_dns_fallback);
    host.lines(source, &manifest, &entries, live, episode, request, None)
}
