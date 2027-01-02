use super::*;

// NativeHost only supplies this declaration after the local adult confirmation.
pub(super) fn eligible(input: &Value, response: &Value, address: &Url) -> bool {
    response["status"] == 200
        && response["url"] == address.as_str()
        && response["confirmationRequired"] == true
        && response["challenge"] != true
        && response["firewallBlocked"] != true
        && input["confirmation"]["readySelector"]
            .as_str()
            .is_some_and(|s| !s.is_empty())
        && input["mediaSession"].is_null()
        && input["documentDomains"].is_null()
        && input["method"] == "GET"
        && input["body"].is_null()
        && input["responseType"] != "base64"
        && input["credentials"] != "omit"
        && input["allowConfirmation"] != false
        && input["allowDocument"] != false
        && input["redirect"] != "error"
        && input["headers"]
            .as_object()
            .is_none_or(|h| h.keys().all(|k| k == "accept"))
}

pub(super) fn has_cookies(rule: &Value, headers: &[String]) -> bool {
    rule["requiredCookies"].as_array().is_none_or(|names| {
        names.iter().all(|name| {
            headers.iter().any(|line| {
                line.split(';')
                    .next()
                    .and_then(|p| p.split_once('='))
                    .is_some_and(|(key, value)| Some(key) == name.as_str() && !value.is_empty())
            })
        })
    })
}

#[derive(Default)]
struct Navigation {
    generation: Cell<u32>,
    post: RefCell<Option<Url>>,
    submitted: Cell<bool>,
    receipt: Cell<bool>,
    failed: Cell<bool>,
}

fn policy(view: &WebView, target: Url) -> Rc<Navigation> {
    let state = Rc::new(Navigation::default());
    let nav = state.clone();
    let same_origin =
        move |url: &Url| park_net::public_https(url) && url.origin() == target.origin();
    view.connect_decide_policy(move |_, decision, kind| {
        use webkit6::PolicyDecisionType as Kind;
        let allowed = match kind {
            Kind::NavigationAction => decision
                .downcast_ref::<webkit6::NavigationPolicyDecision>()
                .and_then(|d| d.navigation_action())
                .is_some_and(|action| {
                    let expected = nav.post.take();
                    let Some(request) = action.request() else {
                        return false;
                    };
                    let Some(url) = request
                        .uri()
                        .and_then(|s| Url::parse(&s).ok())
                        .filter(&same_origin)
                    else {
                        return false;
                    };
                    nav.generation.set(nav.generation.get() + 1);
                    if nav.generation.get() > 6 {
                        return false;
                    }
                    nav.receipt.set(false);
                    match request.http_method().as_deref() {
                        Some("GET") => true,
                        Some("POST")
                            if !action.is_redirect()
                                && action.navigation_type()
                                    == webkit6::NavigationType::FormSubmitted
                                && expected.as_ref() == Some(&url)
                                && !nav.submitted.replace(true) =>
                        {
                            true
                        }
                        _ => false,
                    }
                }),
            Kind::Response => decision
                .downcast_ref::<webkit6::ResponsePolicyDecision>()
                .filter(|d| d.is_main_frame_main_resource())
                .is_some_and(|d| {
                    let Some(response) = d.response() else {
                        return false;
                    };
                    if response.status_code() != 200
                        || !response
                            .uri()
                            .and_then(|s| Url::parse(&s).ok())
                            .is_some_and(|url| same_origin(&url))
                    {
                        return false;
                    }
                    let mime = response.mime_type();
                    let receipt = nav.submitted.get()
                        && mime.as_deref() == Some("application/json")
                        && d.request().and_then(|r| r.http_method()).as_deref() == Some("POST");
                    nav.receipt.set(receipt);
                    receipt || mime.as_deref() == Some("text/html")
                }),
            _ => false,
        };
        if allowed && !nav.failed.get() {
            decision.use_();
        } else {
            nav.failed.set(true);
            decision.ignore();
        }
        true
    });
    state
}

impl Host {
    pub(super) async fn confirm_read(
        &self,
        address: &Url,
        input: &Value,
        initial: &CookieManager,
        step: &VerificationStep,
    ) -> Result<Value> {
        // Keep the site document apart from the empty transport document and the persistent profile.
        let session = NetworkSession::new_ephemeral();
        session.set_tls_errors_policy(webkit6::TLSErrorsPolicy::Fail);
        session.set_persistent_credential_storage_enabled(false);
        session.connect_download_started(|_, download| download.cancel());
        let jar = session.cookie_manager().ok_or("CONFIG")?;
        for header in cookie_headers(initial, address).await? {
            add_cookie(&jar, address, &header).await?;
        }
        let view = self.view(&session, input["userAgent"].as_str());
        let rule = &input["confirmation"];
        let birth = rule["auto"]["birthDate"].is_object();
        if birth {
            WebViewExt::settings(&view)
                .ok_or("CONFIG")?
                .set_enable_javascript_markup(false);
        }
        let nav = policy(&view, address.clone());
        filter_resources(
            &view,
            &[address.host_str().ok_or("BLOCKED")?.to_owned()],
            true,
        )
        .await?;
        if !wait_for_load(&view, || view.load_uri(address.as_str())).await? {
            return Err("CONFIRM_REQUIRED");
        }
        let inspect = format!(
            r#"
            const conf = JSON.parse(payload);
            const state = {}(conf, target, submitted === 'yes', mode);
            if (state.startsWith('READY:') && !({})({{gate:conf.selector,ready:conf.readySelector}})) return 'WAITING';
            return state;"#,
            park_ffi::document_confirmation_script(),
            park_ffi::document_ready_script()
        );
        let check = |mode: &str, submitted: bool| {
            let args = glib::VariantDict::new(None);
            args.insert("payload", rule.to_string());
            args.insert("target", address.as_str());
            // WebKitGTK 的异步脚本接口不接受布尔 GVariant。
            args.insert("submitted", if submitted { "yes" } else { "no" });
            args.insert("mode", mode);
            view.call_async_javascript_function_future(
                &inspect,
                Some(&args.end()),
                Some("org.hentaipark.confirmation"),
                None,
            )
        };
        let mut stable = None;
        let mut submitted_on = None;
        let mut submissions = 0;
        let mut returned = false;
        loop {
            if nav.failed.get() {
                return Err("CONFIRM_REQUIRED");
            }
            if !view.is_loading() {
                let generation = nav.generation.get();
                let url = view.uri().ok_or("BLOCKED")?;
                if nav.receipt.replace(false) {
                    if returned {
                        return Err("CONFIRM_REQUIRED");
                    }
                    returned = true;
                    view.load_uri(address.as_str());
                    stable = None;
                    continue;
                }
                let mut observe = submitted_on == Some(generation)
                    || submissions >= 4
                    || (birth && (submissions > 0 || nav.submitted.get()));
                if birth && !observe {
                    let action = check("action", false)
                        .await
                        .map_err(|_| "CONFIRM_REQUIRED")?
                        .to_string();
                    if nav.generation.get() != generation || view.is_loading() {
                        continue;
                    }
                    let url = action
                        .strip_prefix("ACTION:")
                        .and_then(|s| Url::parse(s).ok())
                        .filter(|u| park_net::public_https(u) && u.origin() == address.origin());
                    observe = url.is_none();
                    nav.post.replace(url);
                }
                let state = check("submit", observe)
                    .await
                    .map_err(|_| "CONFIRM_REQUIRED")?
                    .to_string();
                if state == "SUBMITTED" {
                    submitted_on = Some(generation);
                    submissions += 1;
                }
                if state.starts_with("READY:")
                    && !view.is_loading()
                    && nav.generation.get() == generation
                    && has_cookies(rule, &cookie_headers(&jar, address).await?)
                    && view.uri().as_ref() == Some(&url)
                    && nav.generation.get() == generation
                    && !nav.failed.get()
                {
                    // WebKit can replace isolated world globals without a new top-level navigation.
                    let key = (generation, url);
                    let (previous, since) =
                        stable.get_or_insert_with(|| (key.clone(), Instant::now()));
                    if previous != &key {
                        stable = Some((key, Instant::now()));
                    } else if since.elapsed() >= Duration::from_millis(500) {
                        break;
                    }
                } else {
                    stable = None;
                }
            } else {
                stable = None;
            }
            glib::timeout_future(Duration::from_millis(250)).await;
        }
        drop(view);
        step.set("正在重新请求内容");
        let transport = self.view(&session, input["userAgent"].as_str());
        let base = input["origin"].as_str().ok_or("CONFIG")?;
        let origin = base.to_owned();
        super::policy(&transport, move |s| s == origin || s == "about:blank");
        if !wait_for_load(&transport, || {
            transport.load_html("<!doctype html>", Some(base))
        })
        .await?
        {
            return Err("CONFIRM_REQUIRED");
        }
        let mut read = input.clone();
        read["requireReady"] = json!(true);
        let mut page = fetch(&transport, &read).await?;
        let cookies = cookie_headers(&jar, address).await?;
        if page["status"] != 200
            || page["url"] != address.as_str()
            || page["confirmationRequired"] == true
            || page["ready"] != true
            || page["firewallBlocked"] == true
            || !has_cookies(rule, &cookies)
        {
            return Err("CONFIRM_REQUIRED");
        }
        page["cookies"] = json!(cookies);
        page["recoveryAttempted"] = json!(true);
        Ok(page)
    }
}
