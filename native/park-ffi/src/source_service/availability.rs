use super::*;
use park_net::ReadScope;
use serde_json::{json, Value};
use std::collections::{HashMap, HashSet};
use tokio::sync::Semaphore;

#[derive(Clone, Copy, Debug, PartialEq)]
enum Outcome {
    Available,
    Attention,
    LoginRequired,
    Restricted,
    RateLimited,
    Proxy,
    Certificate,
    Configuration,
    Verification,
    TimedOut,
    Unsupported,
    Failed,
    Transient,
    Uncertain,
}

// 保留插件错误码，区分需要用户处理、临时网络故障和列表本身不可用。
fn feed_error(error: &Value) -> Outcome {
    let code = error["code"].as_str().unwrap_or_default();
    match code {
        "UNSUPPORTED" | "INCOMPATIBLE" => return Outcome::Unsupported,
        "CONFIRM_REQUIRED" | "VERIFICATION_REQUIRED" | "CLOUDFLARE" => {
            return Outcome::Verification
        }
        "TIMEOUT" => return Outcome::TimedOut,
        "LOGIN_REQUIRED" => return Outcome::LoginRequired,
        "RATE_LIMITED" => return Outcome::RateLimited,
        "CONFIG" => return Outcome::Configuration,
        "HTTP" | "NETWORK" | "PARSE" | "NOT_FOUND" | "BLOCKED" => {}
        _ => return Outcome::Attention,
    }
    match error["diagnostics"]["reason"].as_str() {
        Some("PROXY") => return Outcome::Proxy,
        Some("TLS_CERTIFICATE") => return Outcome::Certificate,
        Some("PRIVATE_ADDRESS" | "FIREWALL_BLOCKED") => return Outcome::Restricted,
        _ => {}
    }
    // 部分插件仅通过消息参数传递状态码，运行时将参数统一转为字符串。
    let status = [&error["status"], &error["params"]["status"]]
        .into_iter()
        .find_map(|v| v.as_u64().or_else(|| v.as_str()?.parse().ok()));
    match status {
        Some(407) => Outcome::Proxy,
        Some(429) => Outcome::RateLimited,
        _ if code == "BLOCKED" => Outcome::Restricted,
        Some(401) => Outcome::LoginRequired,
        Some(402 | 403 | 423 | 451 | 511) => Outcome::Restricted,
        Some(408 | 504) => Outcome::TimedOut,
        Some(500 | 502 | 503) => Outcome::Transient,
        Some(425 | 500..=599) => Outcome::Uncertain,
        Some(404 | 410) => Outcome::Failed,
        Some(_) => Outcome::Attention,
        None => match code {
            "NETWORK"
                if matches!(
                    error["diagnostics"]["reason"].as_str(),
                    Some("CONNECT_TIMEOUT" | "RECEIVE_TIMEOUT" | "SEND_TIMEOUT")
                ) =>
            {
                Outcome::TimedOut
            }
            "NETWORK" => Outcome::Transient,
            "PARSE" | "NOT_FOUND" => Outcome::Failed,
            _ => Outcome::Attention,
        },
    }
}

impl SourceService {
    fn probe_feed(&self, row: &Value, request: &Request, browsers: &Semaphore) -> Result<Outcome> {
        let key = row["key"].as_str().ok_or(SourceFailure::Storage)?;
        let (manifest, digest) = self
            .catalog
            .manifest_with_digest(key, request.invocation(10))?;
        if row["sha256"]
            .as_str()
            .is_some_and(|sha| !sha.is_empty() && !sha.eq_ignore_ascii_case(&digest))
        {
            return Ok(Outcome::Attention);
        }
        let Some(feeds) = manifest["feeds"].as_array() else {
            return Ok(Outcome::Unsupported);
        };
        // 检测不依赖用户已登录，也不替用户选择分类目录。
        let Some(feed) = feeds
            .iter()
            .filter(|v| v["directory"]["mode"] != "page")
            .min_by_key(|v| {
                if v["key"] == manifest["anonymousDefaultFeed"] {
                    0
                } else if v["key"] == manifest["defaultFeed"] {
                    1
                } else {
                    2
                }
            })
        else {
            return Ok(Outcome::Unsupported);
        };
        let mut options = json!({});
        for option in feed["options"].as_array().into_iter().flatten() {
            if let (Some(name), Some(value)) = (option["key"].as_str(), option.get("default")) {
                options[name] = value.clone();
            }
        }
        let args = [
            feed["key"].clone(),
            json!({"page":1,"offset":0,"options":options,"common":{}}),
        ];
        // 给前台浏览留出 WebView。等待名额不消耗站点的请求和验证时间。
        let browser = manifest["network"]["mode"] == "browser";
        let _permit = if browser {
            Some(self.routes.runtime.block_on(async {
                tokio::select! {
                    _ = request.cancelled.cancelled() => Err(SourceFailure::Cancelled),
                    permit = browsers.acquire() => permit.map_err(|_| SourceFailure::Cancelled),
                }
            })?)
        } else {
            None
        };
        let attempt = |scope: Arc<ReadScope>| -> Result<Outcome> {
            let budget = if browser {
                plugins::browse_budget("feed", request)
            } else {
                request.invocation(10)
            };
            let response = self.catalog.invoke_installed(
                key,
                "feed",
                &args,
                budget.with_read_scope(scope),
                Some(&digest),
            );
            let (_, response) = match response {
                Ok(result) => result,
                Err(error) => return classify_failure(error.into(), request),
            };
            if response["ok"] != true {
                return Ok(feed_error(&response["error"]));
            }
            let page = &response["value"];
            if page["items"].is_array() || page["sections"].is_array() {
                Ok(Outcome::Available)
            } else {
                Ok(Outcome::Failed)
            }
        };
        // 同首页读取一样，只有首次调用的实际只读请求可以授权一次同源、同会话重试。
        let trace = Arc::new(ReadScope::observe_home_feed());
        let first = attempt(trace.clone())?;
        // 浏览器验证超时后重放不能再导航验证页，避免再等一个完整周期。
        if (first == Outcome::Transient || (!browser && first == Outcome::TimedOut))
            && !request.cancelled.is_cancelled()
        {
            if let Some(retry) = trace.feed_retry() {
                return attempt(Arc::new(retry));
            }
        }
        Ok(first)
    }
}

fn classify_failure(error: SourceFailure, request: &Request) -> Result<Outcome> {
    use SourceFailure::*;
    if request.cancelled.is_cancelled() {
        return Err(Cancelled);
    }
    Ok(match error {
        Unsupported => Outcome::Unsupported,
        LoginRequired => Outcome::LoginRequired,
        AccessDenied | AddressRejected | FirewallBlocked => Outcome::Restricted,
        Proxy => Outcome::Proxy,
        Configuration => Outcome::Configuration,
        ConfirmationRequired => Outcome::Verification,
        Timeout | ReceiveTimeout => Outcome::TimedOut,
        Network | Connection | Dns => Outcome::Transient,
        Parse | NotFound => Outcome::Failed,
        _ => Outcome::Attention,
    })
}

#[uniffi::export]
impl SourceService {
    /// 仅检测用户本次指定的站点，最多四个并发任务。取消时不提交部分检测结果。
    pub fn check_site_availability(
        &self,
        keys: Vec<String>,
        request: Arc<Request>,
    ) -> Result<Vec<String>> {
        let selected: HashSet<_> = keys.into_iter().collect();
        let registry = self.catalog.management(&plugins::budget(&request))?;
        let rows: Vec<_> = registry["sources"]
            .as_array()
            .ok_or(SourceFailure::Storage)?
            .iter()
            .filter(|row| {
                row["key"]
                    .as_str()
                    .is_some_and(|key| selected.contains(key))
                    && row["enabled"] != false
            })
            .collect();
        let browsers = Semaphore::new(2);
        let results = site_batch::run(&request, rows.len(), 4, |index| {
            let row = rows[index];
            let outcome = self
                .probe_feed(row, &request, &browsers)
                .or_else(|error| classify_failure(error, &request))?;
            Ok((row, outcome))
        })?;
        let mut checks = HashMap::new();
        for (row, result) in results {
            let status = match result {
                Outcome::Available => "available",
                Outcome::Attention => "attention",
                Outcome::LoginRequired => "login_required",
                Outcome::Restricted => "restricted",
                Outcome::RateLimited => "rate_limited",
                Outcome::Proxy => "proxy",
                Outcome::Certificate => "certificate",
                Outcome::Configuration => "configuration",
                Outcome::Verification => "verification",
                Outcome::TimedOut => "timeout",
                Outcome::Unsupported => "unsupported",
                Outcome::Uncertain | Outcome::Transient => "uncertain",
                Outcome::Failed => "unavailable",
            };
            let key = row["key"].as_str().ok_or(SourceFailure::Storage)?;
            checks.insert(key.to_owned(), (row.clone(), status));
        }
        Ok(self
            .catalog
            .save_site_checks(&checks, &plugins::budget(&request))?)
    }
}

impl SourceService {
    // Never pass signed sample URLs, headers or content through the UI/FFI report.
    fn verify_sample(
        &self,
        key: &str,
        manifest: &Value,
        name: &str,
        sample: &Value,
        request: &Request,
    ) -> Result<()> {
        if name == "media" {
            let grant = VideoSource::from_plugin(manifest, sample)?;
            let live = manifest["category"] == "live";
            let session = self
                .routes
                .sessions
                .partition(key, Purpose::Media)
                .map_err(|_| SourceFailure::Storage)?;
            let token = request.cancelled.child_token();
            let check = async {
                if !grant.hls {
                    return grant
                        .check_prefix(self.routes.transport.clone(), session, &token)
                        .await;
                }
                let client = |line| {
                    park_media::hls::HlsClient::new_with_browser(
                        self.routes.transport.clone(),
                        session.clone(),
                        line,
                        key.into(),
                        self.routes.browser.clone(),
                    )
                };
                let variants = client(grant)?.variants(live, &token).await?;
                let chosen = variants
                    .iter()
                    .min_by_key(|v| v.quality)
                    .ok_or(park_media::Error::Unavailable)?;
                let reader = client(chosen.clone())?;
                let url = reader.video_url();
                let list = reader.media(url, live, &token).await?;
                let first = list
                    .segments
                    .first()
                    .ok_or(park_media::Error::Unavailable)?;
                let bytes = reader.segment(url, first, live, &token).await?;
                if bytes.is_empty() {
                    return Err(park_media::Error::Unavailable);
                }
                Ok(())
            };
            self.routes
                .runtime
                .block_on(async {
                    tokio::time::timeout(std::time::Duration::from_secs(60), check).await
                })
                .map_err(|_| SourceFailure::Timeout)??;
        } else {
            let ua = self.catalog.source_user_agent(key).ok().flatten();
            let loader = park_media::RemoteImages::new_with_browser(
                park_media::ImagePool::new(1, 1),
                self.routes.transport.clone(),
                &self.routes.sessions,
                key,
                Self::declared_domains(manifest),
                self.routes.cache.clone(),
                &manifest["imageDecrypt"],
                ua.as_deref(),
                self.routes.browser.clone(),
                &manifest["imageNetwork"],
                self.routes.image_routes.clone(),
            )?;
            let address = sample["url"].as_str().ok_or(SourceFailure::Parse)?;
            let cache = park_media::image_disk::ImageCacheEntry::new(
                &self.routes.cache,
                key,
                address,
                &manifest["imageDecrypt"],
                0,
            );
            let ticket = loader.load_url(address, manifest["imageHeaders"].clone(), cache)?;
            let image = ticket.wait(|| request.cancelled.is_cancelled())?;
            if image.width == 0 || image.height == 0 {
                return Err(SourceFailure::Parse);
            }
        }
        Ok(())
    }

    fn sample_results(
        &self,
        key: &str,
        manifest: &Value,
        route: &mut Value,
        request: &Request,
    ) -> Result<()> {
        let samples = route
            .as_object_mut()
            .and_then(|r| r.remove("samples"))
            .unwrap_or_default();
        let steps = route["steps"].as_array_mut().ok_or(SourceFailure::Parse)?;
        for step in steps {
            let name = step["name"].as_str().unwrap_or_default();
            if step["code"] != "RESOLVED"
                || !matches!(name, "media" | "cover" | "comic")
                || samples[name].is_null()
            {
                continue;
            }
            if request.cancelled.is_cancelled() {
                return Err(SourceFailure::Cancelled);
            }
            let started = std::time::Instant::now();
            let code = match self.verify_sample(key, manifest, name, &samples[name], request) {
                Ok(()) => "OK",
                Err(SourceFailure::Timeout) => "TIMEOUT",
                Err(SourceFailure::Unsupported) => "UNSUPPORTED",
                Err(SourceFailure::Parse) => "PARSE",
                Err(SourceFailure::AccessDenied) => "DENIED",
                Err(SourceFailure::FirewallBlocked) => "FIREWALL_BLOCKED",
                Err(SourceFailure::ConfirmationRequired) => "CONFIRM_REQUIRED",
                Err(SourceFailure::Cancelled) => return Err(SourceFailure::Cancelled),
                Err(_) => "UNAVAILABLE",
            };
            step["code"] = json!(code);
            if let Some(ms) = step["ms"].as_u64() {
                step["ms"] = json!(ms.saturating_add(started.elapsed().as_millis() as u64));
            }
        }
        Ok(())
    }
}

// Keep the recommendation separate from saved settings. Only successful reads
// qualify, and the stable sort keeps ties in the order they were tested.
fn diagnosis_report(key: &str, routes: Value) -> Value {
    let mut ranks = Vec::new();
    let mut failed = false;
    for route in routes.as_array().into_iter().flatten() {
        let steps = route["steps"].as_array().map(Vec::as_slice).unwrap_or(&[]);
        let passed = steps.iter().any(|s| s["code"] == "OK")
            && steps
                .iter()
                .all(|s| matches!(s["code"].as_str(), Some("OK" | "SKIPPED" | "RESOLVED")));
        let skipped = matches!(steps, [step] if step["code"] == "NO_CREDENTIALS");
        failed |= !passed && !skipped;
        if let Some(key) = route["key"].as_str() {
            let ms = steps
                .first()
                .and_then(|s| s["ms"].as_u64())
                .unwrap_or(u64::MAX);
            ranks.push((!passed, ms, key));
        }
    }
    let recommend = ranks.len() > 1
        && ranks.iter().any(|r| !r.0)
        && routes.as_array().is_some_and(|a| a.len() == ranks.len());
    ranks.sort_by_key(|r| (r.0, r.1));
    let order = recommend.then(|| ranks.iter().map(|r| r.2).collect::<Vec<_>>().join(","));
    json!({"source":key,"routes":routes,"failed":failed,"order":order})
}

#[uniffi::export]
impl SourceService {
    /// Run the selected read-only checks without changing the installed route or availability.
    pub fn diagnose_sites(
        &self,
        keys: Vec<String>,
        options: String,
        request: Arc<Request>,
    ) -> Result<String> {
        let options: Value =
            serde_json::from_str(&options).map_err(|_| SourceFailure::Configuration)?;
        if options["speed"] != true && options["pages"] != true {
            return Err(SourceFailure::Configuration);
        }
        let selected: HashSet<_> = keys.into_iter().collect();
        let registry = self.catalog.management(&plugins::budget(&request))?;
        let rows: Vec<_> = registry["sources"]
            .as_array()
            .ok_or(SourceFailure::Storage)?
            .iter()
            .filter(|row| {
                row["enabled"] != false
                    && row["key"]
                        .as_str()
                        .is_some_and(|key| selected.contains(key))
            })
            .collect();
        // Leave browser slots for interactive requests. Each source keeps its own invocation scope.
        let mut results = site_batch::run(&request, rows.len(), 2, |index| {
            let key = rows[index]["key"].as_str().ok_or(SourceFailure::Storage)?;
            let run = || -> Result<Value> {
                let (manifest, digest) = self
                    .catalog
                    .manifest_with_digest(key, request.invocation(10))?;
                if rows[index]["sha256"]
                    .as_str()
                    .is_some_and(|v| !v.is_empty() && !v.eq_ignore_ascii_case(&digest))
                {
                    return Err(SourceFailure::Configuration);
                }
                let mut routes = Vec::new();
                let mut plans = vec![options.clone()];
                if options["all"] == true && options["endpoint"].is_null() {
                    if let Some(items) = manifest["network"]["endpoints"].as_array() {
                        plans = items
                            .iter()
                            .take(16)
                            .map(|item| {
                                let mut plan = options.clone();
                                plan["endpoint"] = item["key"].clone();
                                plan
                            })
                            .collect();
                    }
                }
                for mut plan in plans {
                    plan["nativeSamples"] = json!(true);
                    if request.cancelled.is_cancelled() {
                        return Err(SourceFailure::Cancelled);
                    }
                    let budget = if options["pages"] == true
                        && (options["full"] == true || options["checks"].is_array())
                    {
                        180
                    } else {
                        45
                    };
                    let invocation = request
                        .invocation(budget)
                        .with_read_scope(Arc::new(ReadScope::observe()));
                    let response = self.catalog.invoke_installed(
                        key,
                        "diagnose",
                        std::slice::from_ref(&plan),
                        invocation,
                        Some(&digest),
                    );
                    let code = match response {
                        Ok((_, reply)) if reply["ok"] == true => {
                            let items = reply["value"].as_array().ok_or(SourceFailure::Parse)?;
                            for mut item in items.iter().cloned() {
                                let mut effective = manifest.clone();
                                if let Some(id) = item["key"].as_str() {
                                    park_runtime::bind_public_endpoint(&mut effective, id);
                                }
                                self.sample_results(key, &effective, &mut item, &request)?;
                                routes.push(item);
                            }
                            continue;
                        }
                        Ok((_, reply)) if reply["error"]["code"] == "LOGIN_REQUIRED" => {
                            "LOGIN_REQUIRED"
                        }
                        Ok((_, reply)) => match feed_error(&reply["error"]) {
                            Outcome::Verification => "CLOUDFLARE",
                            Outcome::Unsupported => "UNSUPPORTED",
                            Outcome::TimedOut => "TIMEOUT",
                            _ => "ERROR",
                        },
                        Err(error) => match classify_failure(error.into(), &request)? {
                            Outcome::TimedOut => "TIMEOUT",
                            Outcome::Verification => "CLOUDFLARE",
                            _ => "ERROR",
                        },
                    };
                    let endpoint = manifest["network"]["endpoints"]
                        .as_array()
                        .and_then(|items| {
                            items.iter().find(|item| item["key"] == plan["endpoint"])
                        });
                    routes.push(json!({
                        "key": plan["endpoint"],
                        "origin": endpoint.and_then(|item| item["origin"].as_str()),
                        "steps": [{"name":"entry","code":code}]
                    }));
                }
                Ok(json!(routes))
            };
            let routes = match run() {
                Ok(routes) => routes,
                Err(SourceFailure::Cancelled) => return Err(SourceFailure::Cancelled),
                Err(_) => json!([{"steps":[{"name":"entry","code":"ERROR"}]}]),
            };
            Ok((index, diagnosis_report(key, routes)))
        })?;
        results.sort_by_key(|(index, _)| *index);
        Ok(Value::Array(results.into_iter().map(|(_, item)| item).collect()).to_string())
    }
}

#[cfg(test)]
mod diagnostic_tests {
    use super::*;

    #[test]
    fn missing_credentials_are_skipped_and_not_ranked() {
        for (code, failed) in [("NO_CREDENTIALS", false), ("INVALID_CREDENTIALS", true)] {
            let route = json!({"key":"main","steps":[{"name":"account","code":code}]});
            let report = diagnosis_report("sample", json!([route]));
            assert_eq!(report["failed"], failed);
            assert!(report["order"].is_null());
        }
    }

    #[test]
    fn failed_reads_do_not_win_by_returning_early() {
        let routes = json!([
            {"key":"a","steps":[{"code":"TIMEOUT","ms":1}]},
            {"key":"b","steps":[{"code":"OK","ms":300}]},
            {"key":"c","steps":[{"code":"OK","ms":100}]}
        ]);
        let report = diagnosis_report("sample", routes.clone());
        assert_eq!(report["order"], "c,b,a");
        assert_eq!(report["failed"], true);
        assert_eq!(report["routes"], routes);
    }
}
