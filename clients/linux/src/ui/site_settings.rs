use super::*;
use std::collections::{HashMap, HashSet};

fn diagnostic_text(key: &str) -> &str {
    match key {
        "feed" => "首页",
        "ranking" => "排行榜",
        "search" => "搜索",
        "filters" => "筛选",
        "page2" => "第二页",
        "detail" => "详情",
        "cover" => "封面",
        "comments" => "评论",
        "comic" => "漫画",
        "novel" => "小说",
        "article" => "图文",
        "media" => "媒体",
        "game" => "游戏",
        "offers" => "游戏资源",
        "card" => "角色卡",
        "magnets" => "磁链",
        "subscription" => "订阅",
        "reverse" => "图片反搜",
        "speed" => "响应测速",
        "entry" => "当前首选域名",
        "OK" => "检查通过",
        "SKIPPED" => "未执行",
        "RESOLVED" => "仅解析地址",
        "UPLOAD_REQUIRED" => "需要手动上传",
        "account" => "站点账号",
        "NO_CREDENTIALS" => "未配置登录凭证，已跳过检查",
        "INVALID_CREDENTIALS" => "登录凭证无效或已过期，请重新登录",
        "AUTH_UNVERIFIED" => "无法确认登录状态，请先登录后重试",
        "LOGIN_REQUIRED" => "需要登录",
        "NO_SAMPLE" => "无可用样本",
        "ERROR" => "连通性检查失败",
        "CONFIG" => "站点配置无效",
        _ => key,
    }
}

type ReviewOrder = Rc<dyn Fn(String)>;

pub(super) fn diagnose(
    shell: Rc<Shell>,
    keys: Vec<String>,
    names: HashMap<String, String>,
    review: Option<ReviewOrder>,
) {
    let page = shell.page(&shell.tr("站点诊断"), false);
    let header = row(12);
    header.add_css_class("park-section");
    let spinner = gtk::Spinner::new();
    header.append(&spinner);
    let description = column(4);
    description.set_hexpand(true);
    let status = section_heading("");
    description.append(&status);
    description.append(&dim_label(&shell.tr("检查所有域名的响应时间和页面连通性")));
    header.append(&description);
    let start = gtk::Button::with_label(&shell.tr("开始检查"));
    start.set_valign(gtk::Align::Center);
    let output = column(8);
    let scope = page.scope.clone();
    let retry = gtk::Button::with_label(&shell.tr("复查失败站点"));
    retry.set_valign(gtk::Align::Center);
    retry.add_css_class("suggested-action");
    retry.set_visible(false);
    header.append(&retry);
    header.append(&start);
    page.body.append(&header);
    page.body.append(&dim_label(
        &shell.tr("仅解析地址不代表已播放。检查不会自动上传图片。"),
    ));
    page.body.append(&output);
    if keys.is_empty() {
        status.set_text(&shell.tr("未检测"));
        start.set_sensitive(false);
        return;
    }
    let failed = Rc::new(RefCell::new(Vec::<String>::new()));
    let retrying = Rc::new(Cell::new(false));
    let (retry_flag, begin) = (retrying.clone(), start.downgrade());
    retry.connect_clicked(move |_| {
        if let Some(b) = begin.upgrade() {
            retry_flag.set(true);
            b.emit_clicked();
        }
    });
    start.connect_clicked(move |b| {
        if spinner.is_spinning() {
            scope.cancel();
            spinner.stop();
            spinner.set_visible(false);
            status.set_text(&shell.tr("已取消"));
            b.set_label(&shell.tr("重新检查"));
            return;
        }
        let source_count = keys.len();
        let targets = if retrying.replace(false) {
            failed.borrow().clone()
        } else {
            keys.clone()
        };
        clear(&output);
        spinner.set_visible(true);
        spinner.start();
        status.set_text(&format!("{} · {}", shell.tr("正在检查"), targets.len()));
        retry.set_visible(false);
        b.set_label(&shell.tr("取消"));
        let plan = json!({"speed":true, "all":true, "pages":true, "full":true});
        let (spinner, status, names) = (spinner.clone(), status.clone(), names.clone());
        let service = shell.app.service.clone();
        let (b, s, out) = (b.clone(), shell.clone(), output.clone());
        let (failed, retry, review) = (failed.clone(), retry.clone(), review.clone());
        scope.run(
            move |r| {
                parse(
                    &service
                        .diagnose_sites(targets, plan.to_string(), r)
                        .map_err(source_error)?,
                )
            },
            move |result| {
                spinner.stop();
                spinner.set_visible(false);
                b.set_label(&s.tr("重新检查"));
                let value = match result {
                    Err(e) => {
                        status.set_text(&s.tr(e));
                        return;
                    }
                    Ok(value) => value,
                };
                status.set_text(&format!("{} · {}", s.tr("已完成"), rows(&value).len()));
                failed.borrow_mut().clear();
                for site in rows(&value) {
                    if site["failed"] == true {
                        failed.borrow_mut().push(string(site, "source"));
                    }
                    let routes = rows(&site["routes"]);
                    let steps = || routes.iter().flat_map(|route| rows(&route["steps"]));
                    let key = string(site, "source");
                    let title = names.get(&key).filter(|s| !s.is_empty()).unwrap_or(&key);
                    let note = if let Some(issue) = steps()
                        .find(|v| v["name"] == "account" || v["code"] == "INVALID_CREDENTIALS")
                    {
                        s.tr(diagnostic_text(&string(issue, "code")))
                    } else if site["failed"] == true || routes.is_empty() {
                        s.tr(if steps().any(|v| v["code"] == "OK") {
                            "部分可用"
                        } else {
                            "连通性检查失败"
                        })
                    } else {
                        s.tr("检查通过")
                    };
                    let block = column(8);
                    block.add_css_class("park-section");
                    let head = column(4);
                    head.append(&section_heading(title));
                    head.append(&dim_label(&note));
                    out.append(&block);
                    if steps().all(|v| v["name"] == "account") {
                        block.append(&head);
                        continue;
                    }
                    let expander = gtk::Expander::new(None);
                    expander.set_label_widget(Some(&head));
                    expander.set_expanded(rows(&value).len() == 1);
                    let detail = column(8);
                    detail.set_margin_top(12);
                    expander.set_child(Some(&detail));
                    block.append(&expander);
                    for route in routes {
                        detail.append(&gtk::Separator::new(gtk::Orientation::Horizontal));
                        detail.append(&section_heading(
                            string(route, "origin").trim_start_matches("https://"),
                        ));
                        for step in rows(&route["steps"]) {
                            let line = row(12);
                            let name = label(&s.tr(diagnostic_text(&string(step, "name"))));
                            name.set_hexpand(true);
                            line.append(&name);
                            line.append(&dim_label(&s.tr(diagnostic_text(&string(step, "code")))));
                            if let Some(ms) = step["ms"].as_u64() {
                                line.append(&label(&format!("{ms} ms")));
                            }
                            detail.append(&line);
                        }
                    }
                    if let (Some(apply), Some(order)) = (review.clone(), site["order"].as_str()) {
                        let (order, parent) = (order.to_string(), s.clone());
                        detail.append(&button(&s.tr("按结果排序"), move || {
                            apply(order.clone());
                            parent.pop();
                        }));
                    }
                }
                retry.set_visible(!failed.borrow().is_empty() && failed.borrow().len() < source_count);
            },
        );
    });
    start.emit_clicked();
}

pub(super) fn open(shell: Rc<Shell>, manifest: Rc<Value>) {
    let title = format!("{} · {}", string(&manifest, "name"), shell.tr("站点设置"));
    let page = shell.page(&title, false);
    loading(&page.body, &shell.app);
    let service = shell.app.service.clone();
    let site = string(&manifest, "key");
    page.scope.clone().run(
        move |r| parse(&service.source_options(site, r).map_err(source_error)?),
        move |result| {
            clear(&page.body);
            let data = match result {
                Ok(x) => x,
                Err(e) => {
                    page.body.append(&label(&shell.tr(e)));
                    return;
                }
            };
            let copy =
                park_ffi::CopyCatalog::new(shell.app.locale(), Some(manifest["i18n"].to_string()))
                    .ok();
            let mut review: Option<ReviewOrder> = None;
            let card = column(12);
            card.add_css_class("park-section");

            let mut deferred_fields: Vec<(String, Rc<Cell<bool>>, Box<dyn Fn() -> Value>)> =
                Vec::new();

            for spec in rows(&manifest["settings"]) {
                if spec["key"] == "managedAccount" {
                    if manifest["account"]["managedAccount"] == true {
                        managed(
                            &shell,
                            &page,
                            &card,
                            &manifest,
                            data["values"]["managedAccount"] == true,
                        );
                    }
                    continue;
                }
                let key = string(spec, "key");
                let value = data["values"].get(&key).unwrap_or(&spec["default"]);
                let name = copy.as_ref().map_or_else(
                    || shell.tr(&string(spec, "label")),
                    |c| c.text(string(spec, "label"), Default::default()),
                );
                if key == "siteEndpointOrder" && spec["endpoints"].is_array() {
                    let mut choices = rows(&spec["endpoints"]).to_vec();
                    let order = value.as_str().unwrap_or("");
                    choices.sort_by_key(|v| {
                        order
                            .split(',')
                            .position(|id| v["key"] == id)
                            .unwrap_or(usize::MAX)
                    });
                    let keys = Rc::new(RefCell::new(
                        choices.iter().map(|v| string(v, "key")).collect::<Vec<_>>(),
                    ));
                    let dirty = Rc::new(Cell::new(false));
                    let restored = Rc::new(Cell::new(false));
                    let defaults = rows(&spec["endpoints"])
                        .iter()
                        .map(|v| string(v, "key"))
                        .collect::<Vec<_>>();
                    let header = row(8);
                    let title = section_heading(&name);
                    title.set_hexpand(true);
                    header.append(&title);
                    card.append(&header);
                    let mut labels = Vec::new();
                    let mut buttons = Vec::new();
                    for i in 0..choices.len() {
                        let line = row(8);
                        line.append(&dim_label(&(i + 1).to_string()));
                        let host = label("");
                        host.set_hexpand(true);
                        line.append(&host);
                        labels.push(host);
                        for (offset, icon, text) in [
                            (-1, "go-up-symbolic", "上移"),
                            (1, "go-down-symbolic", "下移"),
                        ] {
                            let btn = gtk::Button::from_icon_name(icon);
                            btn.add_css_class("flat");
                            btn.set_tooltip_text(Some(&shell.tr(text)));
                            let target = i
                                .checked_add_signed(offset)
                                .filter(|to| *to < choices.len());
                            btn.set_sensitive(target.is_some());
                            line.append(&btn);
                            if let Some(to) = target {
                                buttons.push((btn, i, to));
                            }
                        }
                        card.append(&line);
                    }
                    let refresh = Rc::new(move |list: &[String]| {
                        for (key, host) in list.iter().zip(&labels) {
                            if let Some(entry) = choices.iter().find(|v| v["key"] == key.as_str()) {
                                host.set_text(
                                    string(entry, "origin").trim_start_matches("https://"),
                                );
                            }
                        }
                    });
                    refresh(&keys.borrow());
                    let update = {
                        let (keys, dirty, restored) =
                            (keys.clone(), dirty.clone(), restored.clone());
                        Rc::new(move |order: Vec<String>, reset: bool| {
                            dirty.set(true);
                            restored.set(reset);
                            refresh(&order);
                            *keys.borrow_mut() = order;
                        })
                    };
                    for (btn, i, to) in buttons {
                        let (keys, update) = (keys.clone(), update.clone());
                        btn.connect_clicked(move |_| {
                            let mut list = keys.borrow().clone();
                            list.swap(i, to);
                            update(list, false);
                        });
                    }
                    let reset = update.clone();
                    let restore = button(&shell.tr("恢复默认"), move || {
                        reset(defaults.clone(), true)
                    });
                    restore.add_css_class("flat");
                    header.append(&restore);
                    let selected = keys.clone();
                    review = Some(Rc::new(move |order| {
                        let mut list = selected.borrow().clone();
                        list.sort_by_key(|key| {
                            order
                                .split(',')
                                .position(|id| id == key)
                                .unwrap_or(usize::MAX)
                        });
                        update(list, false);
                    }));
                    deferred_fields.push((
                        key,
                        dirty,
                        Box::new(move || {
                            if restored.get() {
                                json!("")
                            } else {
                                json!(keys.borrow().join(","))
                            }
                        }),
                    ));
                    continue;
                }
                match spec["type"].as_str() {
                    Some("switch") => {
                        // Instant-save switches without needing a per-field save button.
                        let toggle = gtk::CheckButton::with_label(&name);
                        let initial = value == true;
                        toggle.set_active(initial);
                        let site = string(&manifest, "key");
                        let service = shell.app.service.clone();
                        let (s, button) = (shell.clone(), toggle.downgrade());
                        let save = page.scope.choice(
                            initial,
                            move |next, r| {
                                service
                                    .set_source_option(
                                        site.clone(),
                                        key.clone(),
                                        json!(next).to_string(),
                                        r,
                                    )
                                    .map(|_| ())
                                    .map_err(source_error)
                            },
                            move |saved, result| match result {
                                Ok(()) => s.toast(&s.tr("已保存")),
                                Err(e) => {
                                    if let Some(b) = button.upgrade() {
                                        b.set_active(saved);
                                    }
                                    s.toast(&s.tr(e));
                                }
                            },
                        );
                        toggle.connect_toggled(move |b| save(b.is_active()));
                        card.append(&toggle);
                    }
                    Some("select") => {
                        let dirty = Rc::new(Cell::new(false));
                        let options = rows(&spec["values"]).to_vec();
                        let labels: Vec<String> = options
                            .iter()
                            .map(|opt| {
                                copy.as_ref().map_or_else(
                                    || shell.tr(&string(opt, "label")),
                                    |c| c.text(string(opt, "label"), Default::default()),
                                )
                            })
                            .collect();
                        let menu = gtk::DropDown::from_strings(
                            &labels.iter().map(String::as_str).collect::<Vec<_>>(),
                        );
                        let initial = options
                            .iter()
                            .position(|v| v["value"] == *value)
                            .unwrap_or(0) as u32;
                        menu.set_selected(initial);
                        let d = dirty.clone();
                        menu.connect_selected_notify(move |_| d.set(true));

                        let line = row(12);
                        let lbl = label(&name);
                        lbl.set_hexpand(true);
                        line.append(&lbl);
                        line.append(&menu);
                        card.append(&line);
                        deferred_fields.push((
                            key,
                            dirty,
                            Box::new(move || {
                                options
                                    .get(menu.selected() as usize)
                                    .map(|o| o["value"].clone())
                                    .unwrap_or_default()
                            }),
                        ));
                    }
                    Some("password" | "text") => {
                        let dirty = Rc::new(Cell::new(false));
                        let entry = gtk::Entry::new();
                        let private = spec["type"] == "password" || spec["secret"] == true;
                        entry.set_visibility(!private);
                        if !private {
                            entry.set_text(value.as_str().unwrap_or(""));
                        }
                        let d = dirty.clone();
                        entry.connect_changed(move |_| d.set(true));
                        let lbl = dim_label(&name);
                        card.append(&lbl);
                        card.append(&entry);
                        deferred_fields.push((
                            key,
                            dirty,
                            Box::new(move || json!(entry.text().as_str())),
                        ));
                    }
                    _ => continue,
                }
            }

            if !deferred_fields.is_empty() {
                let save_bar = row(8);
                save_bar.set_halign(gtk::Align::End);
                let save_btn = gtk::Button::with_label(&shell.tr("保存"));
                save_btn.add_css_class("suggested-action");
                let fields = Rc::new(deferred_fields);
                let (site, s, p) = (string(&manifest, "key"), shell.clone(), page.clone());
                save_btn.connect_clicked(move |b| {
                    let updates: Vec<(String, String)> = fields
                        .iter()
                        .filter(|(_, dirty, _)| dirty.get())
                        .map(|(k, _, pickup)| (k.clone(), pickup().to_string()))
                        .collect();
                    if updates.is_empty() {
                        s.toast(&s.tr("已保存"));
                        return;
                    }
                    let (site, service, b_ref, s_ref, fields_ref) = (
                        site.clone(),
                        s.app.service.clone(),
                        b.clone(),
                        s.clone(),
                        fields.clone(),
                    );
                    b.set_sensitive(false);
                    p.scope.run(
                        move |r| {
                            for (k, v) in updates {
                                service
                                    .set_source_option(site.clone(), k, v, r.clone())
                                    .map_err(source_error)?;
                            }
                            Ok(())
                        },
                        move |res| {
                            b_ref.set_sensitive(true);
                            match res {
                                Ok(()) => {
                                    for (_, dirty, _) in fields_ref.iter() {
                                        dirty.set(false);
                                    }
                                    s_ref.toast(&s_ref.tr("已保存"));
                                }
                                Err(e) => s_ref.toast(&s_ref.tr(e)),
                            }
                        },
                    );
                });
                save_bar.append(&save_btn);
                card.append(&save_bar);
            }

            let (s, id, spec) = (shell.clone(), string(&manifest, "key"), manifest.clone());
            let check = button(&shell.tr("站点诊断"), move || {
                diagnose(
                    s.clone(),
                    vec![id.clone()],
                    HashMap::from([(id.clone(), string(&spec, "name"))]),
                    review.clone(),
                )
            });
            check.add_css_class("suggested-action");
            check.set_valign(gtk::Align::Center);
            let diagnostics = row(12);
            diagnostics.add_css_class("park-section");
            let hint = dim_label(&shell.tr("检查所有域名的响应时间和页面连通性"));
            hint.set_hexpand(true);
            diagnostics.append(&hint);
            diagnostics.append(&check);
            page.body.append(&diagnostics);
            if card.first_child().is_some() {
                page.body.append(&card);
            }

            let danger_box = row(8);
            let (s, p, m) = (shell.clone(), page.clone(), manifest.clone());
            let clear_btn = button(&shell.tr("清除站点 Cookie"), move || {
                let (s, p, site) = (s.clone(), p.clone(), string(&m, "key"));
                let confirm = gtk::AlertDialog::builder()
                    .modal(true)
                    .message(format!(
                        "{} · {}",
                        string(&m, "name"),
                        s.tr("清除站点 Cookie")
                    ))
                    .detail(s.tr("清除后可能需要重新登录或再次通过站点验证。"))
                    .buttons([s.tr("取消"), s.tr("确定")])
                    .cancel_button(0)
                    .default_button(0)
                    .build();
                let parent = s.window.clone();
                confirm.choose(Some(&parent), gio::Cancellable::NONE, move |response| {
                    if response != Ok(1) {
                        return;
                    }
                    let (service, host, key) =
                        (s.app.service.clone(), s.app.browser.clone(), site.clone());
                    p.scope.clone().run(
                        move |r| {
                            service
                                .clear_site_cookies(key, Box::new(host), r)
                                .map_err(source_error)
                        },
                        move |result| {
                            let scope = p.scope.clone();
                            let token = scope.token();
                            glib::spawn_future_local(async move {
                                let ok =
                                    result.is_ok() && s.app.browser.clear_site(&site).await.is_ok();
                                if scope.current(&token) {
                                    s.toast(&s.tr(if ok { "完成" } else { "加载失败" }));
                                }
                            });
                        },
                    );
                });
            });
            clear_btn.add_css_class("park-danger");
            danger_box.append(&clear_btn);
            page.body.append(&danger_box);
        },
    );
}

pub(super) fn account(shell: Rc<Shell>, manifest: Rc<Value>) {
    let page = shell.page(&shell.tr("站点账号"), false);
    render_account(shell, page, manifest);
}

fn render_account(shell: Rc<Shell>, page: Page, m: Rc<Value>) {
    loading(&page.body, &shell.app);
    let key = string(&m, "key");
    let service = shell.app.service.clone();
    let status = m["capabilities"]["status"] == true;
    page.scope.clone().run(
        move |r| {
            if status {
                service.site_account(key, r).map(Some).map_err(source_error)
            } else {
                Ok(None)
            }
        },
        move |result| {
            clear(&page.body);
            let card = column(12);
            card.add_css_class("park-section");
            if let Ok(Some(account)) = &result {
                let status_row = row(8);
                let badge = label(&shell.tr(if account.logged_in {
                    "已登录"
                } else {
                    "需要登录"
                }));
                badge.add_css_class(if account.logged_in {
                    "park-badge-accent"
                } else {
                    "park-badge"
                });
                status_row.append(&badge);
                if !account.name.is_empty() {
                    let name_lbl = section_heading(&account.name);
                    status_row.append(&name_lbl);
                }
                card.append(&status_row);
            } else if let Err(e) = result {
                card.append(&label(&shell.tr(e)));
            }
            let copy =
                park_ffi::CopyCatalog::new(shell.app.locale(), Some(m["i18n"].to_string())).ok();
            let text = |v: &Value, k: &str| {
                copy.as_ref().map_or_else(
                    || shell.tr(&string(v, k)),
                    |c| c.text(string(v, k), Default::default()),
                )
            };
            for key in ["title", "hint"] {
                if let Some(raw) = m["account"][key].as_str().filter(|x| !x.is_empty()) {
                    let caption = copy.as_ref().map_or_else(
                        || shell.tr(raw),
                        |c| c.text(raw.to_owned(), Default::default()),
                    );
                    card.append(&dim_label(&caption));
                }
            }
            if m["capabilities"]["favorites"] == true {
                let (s, m) = (shell.clone(), m.clone());
                let fav_btn = pill_button(&shell.tr("原站收藏"), move || {
                    favorites(s.clone(), m.clone())
                });
                fav_btn.set_halign(gtk::Align::Start);
                card.append(&fav_btn);
            }
            // The manifest exports fields and status. Login/logout are account methods.
            if !rows(&m["account"]["fields"]).is_empty() {
                let mut fields = HashMap::new();
                for field in rows(&m["account"]["fields"]) {
                    let editor = gtk::Entry::new();
                    editor.set_visibility(field["secret"] != true && field["type"] != "password");
                    card.append(&dim_label(&text(field, "label")));
                    card.append(&editor);
                    fields.insert(string(field, "key"), editor);
                }
                if !fields.is_empty() {
                    let (s, p, m) = (shell.clone(), page.clone(), m.clone());
                    let submit = gtk::Button::with_label(&shell.tr("登录"));
                    submit.add_css_class("suggested-action");
                    submit.set_halign(gtk::Align::Start);
                    submit.connect_clicked(move |b| {
                        let values = fields
                            .iter()
                            .map(|(k, v)| (k.clone(), v.text().to_string()))
                            .collect();
                        for editor in fields.values() {
                            if !gtk::prelude::EntryExt::is_visible(editor) {
                                editor.set_text("");
                            }
                        }
                        let (site, service, b) =
                            (string(&m, "key"), s.app.service.clone(), b.clone());
                        let (s, p2, m) = (s.clone(), p.clone(), m.clone());
                        b.set_sensitive(false);
                        p.scope.run(
                            move |r| service.sign_in(site, values, r).map_err(source_error),
                            move |reply| {
                                b.set_sensitive(true);
                                match reply {
                                    Ok(_) => {
                                        s.toast(&s.tr("已登录"));
                                        render_account(s, p2, m);
                                    }
                                    Err(e) => s.toast(&s.tr(e)),
                                }
                            },
                        );
                    });
                    card.append(&submit);
                }
            }
            let action_bar = row(8);
            if let Some(url) = m["account"]["loginUrl"]
                .as_str()
                .filter(|s| !s.trim().is_empty())
            {
                let (s, p, m, url) = (shell.clone(), page.clone(), m.clone(), url.to_string());
                let web_btn = button(&shell.tr("网页登录"), move || {
                    let (service, site, address) =
                        (s.app.service.clone(), string(&m, "key"), url.clone());
                    let (s, p2, m, url) = (s.clone(), p.clone(), m.clone(), url.clone());
                    p.scope.run(
                        move |r| {
                            service
                                .site_document(site, address, true, r)
                                .map_err(source_error)
                        },
                        move |r| {
                            if let Ok(session) = r {
                                let (s2, p2, m2) = (s.clone(), p2.clone(), m.clone());
                                crate::browser::open_site(
                                    &s.window,
                                    &s.app.browser,
                                    &string(&m, "key"),
                                    session,
                                    &url,
                                    true,
                                    &s.tr("完成"),
                                    move |ok| {
                                        if ok {
                                            render_account(s2.clone(), p2.clone(), m2.clone());
                                        }
                                    },
                                );
                            } else {
                                s.toast(&s.tr("加载失败"));
                            }
                        },
                    );
                });
                action_bar.append(&web_btn);
            }
            if matches!(&result, Ok(Some(a)) if a.logged_in || a.configured) {
                let (s, p, m) = (shell.clone(), page.clone(), m.clone());
                let out_btn = gtk::Button::with_label(&shell.tr("退出登录"));
                out_btn.add_css_class("park-danger");
                out_btn.connect_clicked(move |btn| {
                    let (s, p, m, btn) = (s.clone(), p.clone(), m.clone(), btn.clone());
                    let confirm = gtk::AlertDialog::builder()
                        .modal(true)
                        .message(format!("{} · {}", string(&m, "name"), s.tr("退出登录")))
                        .buttons([s.tr("取消"), s.tr("退出登录")])
                        .cancel_button(0)
                        .default_button(0)
                        .build();
                    let parent = s.window.clone();
                    confirm.choose(Some(&parent), gio::Cancellable::NONE, move |reply| {
                        if reply != Ok(1) {
                            return;
                        }
                        btn.set_sensitive(false);
                        let (service, key) = (s.app.service.clone(), string(&m, "key"));
                        let (host, site) = (s.app.browser.clone(), key.clone());
                        p.scope.clone().run(
                            move |r| {
                                service
                                    .sign_out(key.clone(), r.clone())
                                    .map_err(source_error)?;
                                service
                                    .clear_site_cookies(key, Box::new(host), r)
                                    .map_err(source_error)
                            },
                            move |r| {
                                let token = p.scope.token();
                                glib::spawn_future_local(async move {
                                    let ok =
                                        r.is_ok() && s.app.browser.clear_site(&site).await.is_ok();
                                    if !p.scope.current(&token) {
                                        return;
                                    }
                                    if ok {
                                        s.toast(&s.tr("已退出登录"));
                                        render_account(s, p, m);
                                    } else {
                                        btn.set_sensitive(true);
                                        s.toast(&s.tr("加载失败"));
                                    }
                                });
                            },
                        );
                    });
                });
                action_bar.append(&out_btn);
            }
            if action_bar.first_child().is_some() {
                card.append(&action_bar);
            }
            page.body.append(&card);
        },
    );
}

fn managed(shell: &Rc<Shell>, page: &Page, container: &gtk::Box, m: &Rc<Value>, enabled: bool) {
    let (s, p, m) = (shell.clone(), page.clone(), m.clone());
    let toggle = gtk::CheckButton::with_label(&shell.tr("专用自动维护账号"));
    toggle.set_active(enabled);
    toggle.connect_toggled(move |check| {
        if check.is_active() == enabled {
            return;
        }
        let (s, p, m, check) = (s.clone(), p.clone(), m.clone(), check.clone());
        let confirm = gtk::AlertDialog::builder()
            .modal(true)
            .message(s.tr(if enabled {
                "专用自动维护账号"
            } else {
                "启用专用自动维护账号？"
            }))
            .detail(string(&m, "name"))
            .buttons([s.tr("取消"), s.tr(if enabled { "停用" } else { "启用" })])
            .cancel_button(0)
            .default_button(0)
            .build();
        let parent = s.window.clone();
        confirm.choose(Some(&parent), gio::Cancellable::NONE, move |result| {
            if result != Ok(1) {
                check.set_active(enabled);
                return;
            }
            let key = string(&m, "key");
            let service = s.app.service.clone();
            p.body.set_sensitive(false);
            p.scope.clone().run(
                move |r| {
                    service
                        .set_managed_account(key, !enabled, r)
                        .map_err(source_error)
                },
                move |res| {
                    p.body.set_sensitive(true);
                    if let Err(e) = res {
                        check.set_active(enabled);
                        s.toast(&s.tr(e));
                    } else {
                        s.toast(&s.tr("已保存"));
                        s.pop();
                        open(s, m);
                    }
                },
            );
        });
    });
    container.append(&toggle);
}

pub(super) fn open_favorites(shell: Rc<Shell>, key: String) {
    let page = shell.page(&shell.tr("原站收藏"), false);
    browse::manifest(shell, page, key, |shell, page, manifest| {
        if manifest["capabilities"]["favorites"] == true {
            render_favorites(shell, page, Rc::new(manifest));
        } else {
            page.body.append(&label(&shell.tr("暂无内容")));
        }
    });
}

fn favorites(shell: Rc<Shell>, m: Rc<Value>) {
    let page = shell.page(&shell.tr("原站收藏"), false);
    render_favorites(shell, page, m);
}

fn render_favorites(shell: Rc<Shell>, page: Page, m: Rc<Value>) {
    page.body.append(&label(&string(&m, "name")));
    if m["capabilities"]["favoriteFolders"] == true {
        let (s, m) = (shell.clone(), m.clone());
        let folder_bar = row(6);
        let folder_scroll = gtk::ScrolledWindow::builder()
            .child(&folder_bar)
            .vscrollbar_policy(gtk::PolicyType::Never)
            .hscrollbar_policy(gtk::PolicyType::Automatic)
            .propagate_natural_height(true)
            .build();
        page.body.append(&folder_scroll);
        browse::read(
            s.clone(),
            page.clone(),
            string(&m, "key"),
            park_ffi::BrowseMethod::FavoriteFolders,
            json!([]),
            move |result| {
                let folders = match result {
                    Ok(v) => v,
                    Err(e) => {
                        s.toast(&s.tr(e));
                        return;
                    }
                };
                for folder in rows(&folders) {
                    let (s, m, id) = (s.clone(), m.clone(), string(folder, "id"));
                    if id.is_empty() {
                        continue;
                    }
                    let name = string(folder, "name");
                    let title = format!("{} · {}", string(&m, "name"), name);
                    folder_bar.append(&pill_button(&name, move || {
                        let page = s.page(&title, false);
                        start_favorites_feed(s.clone(), page, m.clone(), Some(id.clone()));
                    }));
                }
            },
        );
    }
    start_favorites_feed(shell, page, m, None);
}

struct FavoritesFeed {
    shell: Rc<Shell>,
    page: Page,
    manifest: Rc<Value>,
    folder: Option<String>,
    grid: gtk::FlowBox,
    footer: gtk::Box,
    loading: Cell<bool>,
    has_next: Cell<bool>,
    next_page: Cell<usize>,
    cursor: RefCell<Value>,
    visited_cursors: RefCell<HashSet<String>>,
    seen_ids: RefCell<HashSet<String>>,
    playback: browse::ShortList,
    card_size: Cell<Option<(i32, i32)>>,
    empty_streak: Cell<u8>,
    total_shown: Cell<usize>,
    failed_covers: Rc<RefCell<HashSet<String>>>,
}

fn start_favorites_feed(shell: Rc<Shell>, page: Page, manifest: Rc<Value>, folder: Option<String>) {
    let grid = gtk::FlowBox::builder()
        .homogeneous(true)
        .selection_mode(gtk::SelectionMode::None)
        .column_spacing(12)
        .row_spacing(12)
        .min_children_per_line(1)
        .max_children_per_line(8)
        .build();
    let footer = column(8);
    footer.add_css_class("park-footer");
    footer.set_halign(gtk::Align::Center);
    let search = gtk::SearchEntry::new();
    search.set_placeholder_text(Some(&shell.tr("搜索已加载的收藏")));
    let query = search.downgrade();
    grid.set_filter_func(move |child| {
        let Some(query) = query.upgrade() else {
            return true;
        };
        child
            .widget_name()
            .to_lowercase()
            .contains(&query.text().trim().to_lowercase())
    });
    let target = grid.downgrade();
    search.connect_search_changed(move |_| {
        if let Some(grid) = target.upgrade() {
            grid.invalidate_filter();
        }
    });
    page.body.append(&search);
    page.body.append(&grid);
    page.body.append(&footer);

    let feed = Rc::new(FavoritesFeed {
        shell,
        page: page.clone(),
        manifest,
        folder,
        grid,
        footer,
        loading: Cell::new(false),
        has_next: Cell::new(true),
        next_page: Cell::new(1),
        cursor: RefCell::new(Value::Null),
        visited_cursors: RefCell::new(HashSet::new()),
        seen_ids: RefCell::new(HashSet::new()),
        playback: Default::default(),
        card_size: Cell::new(None),
        empty_streak: Cell::new(0),
        total_shown: Cell::new(0),
        failed_covers: Rc::new(RefCell::new(HashSet::new())),
    });
    let weak = Rc::downgrade(&feed);
    page.attach_auto_paginate(move || {
        if let Some(f) = weak.upgrade() {
            f.load_next(false);
        }
    });
    feed.load_next(true);
}

impl FavoritesFeed {
    fn load_next(self: &Rc<Self>, force: bool) {
        if self.loading.get() || !self.has_next.get() {
            return;
        }
        if !force && self.empty_streak.get() >= 4 {
            return;
        }
        self.loading.set(true);
        let page_num = self.next_page.get();
        let cursor = self.cursor.borrow().clone();
        if self.total_shown.get() == 0 {
            loading(&self.footer, &self.shell.app);
        } else {
            inline_loading(&self.footer, &self.shell.app);
        }

        let mut args = json!({"page": page_num, "cursor": cursor});
        if let Some(f) = &self.folder {
            args["folder"] = json!(f);
        }
        let source = string(&self.manifest, "key");
        let state = self.clone();
        browse::read(
            self.shell.clone(),
            self.page.clone(),
            source.clone(),
            park_ffi::BrowseMethod::Favorites,
            json!([args.clone()]),
            move |result| {
                state.loading.set(false);
                clear(&state.footer);
                let data = match result {
                    Ok(v) => v,
                    Err(e) => {
                        let retry = state.clone();
                        failure(&state.footer, &state.shell.app, e, move || {
                            retry.load_next(true)
                        });
                        if e == "需要登录" && state.manifest["account"].is_object() {
                            let (owner, site) = (state.shell.clone(), state.manifest.clone());
                            state.footer.append(&button(&owner.tr("去登录"), move || {
                                account(owner.clone(), site.clone());
                            }));
                        }
                        return;
                    }
                };
                let raw_items = rows(&data["items"]);
                let filter = state.shell.app.filter();
                let mut visible = Vec::new();
                for item in raw_items {
                    let id = string(item, "id");
                    if id.is_empty() || !state.seen_ids.borrow_mut().insert(id.clone()) {
                        continue;
                    }
                    let title = string(item, "title");
                    let texts = |k: &str| {
                        rows(&item[k])
                            .iter()
                            .filter_map(Value::as_str)
                            .map(str::to_owned)
                            .collect()
                    };
                    if filter
                        .work_match(source.clone(), id, title, texts("tags"), texts("authors"))
                        .is_some()
                    {
                        continue;
                    }
                    visible.push(item.clone());
                }

                let (w, h) = match state.card_size.get() {
                    Some(sz) => sz,
                    None => {
                        let sz = browse::card_dimensions(&state.manifest, &visible);
                        if !visible.is_empty() {
                            state.card_size.set(Some(sz));
                        }
                        sz
                    }
                };

                let covers = browse::Covers::default();
                state.playback.borrow_mut().0.extend_from_slice(&visible);
                for item in &visible {
                    let card = browse::build_work_card(
                        &state.shell,
                        &state.manifest,
                        item,
                        w,
                        h,
                        false,
                        &covers,
                        &state.playback,
                    );
                    let child = gtk::FlowBoxChild::new();
                    child.set_widget_name(&string(item, "title"));
                    child.set_child(Some(&card));
                    state.grid.insert(&child, -1);
                }
                if !covers.borrow().is_empty() {
                    browse::load_source_covers(
                        &state.shell.app,
                        &state.page.scope,
                        source,
                        covers,
                        state.failed_covers.clone(),
                    );
                }

                if visible.is_empty() {
                    state
                        .empty_streak
                        .set(state.empty_streak.get().saturating_add(1));
                } else {
                    state.empty_streak.set(0);
                    state
                        .total_shown
                        .set(state.total_shown.get() + visible.len());
                }

                let next = data["cursor"].clone();
                let cursor_ok = if next.is_null() {
                    true
                } else {
                    state.visited_cursors.borrow_mut().insert(next.to_string())
                };
                let more = data["hasNext"] == true && cursor_ok;
                state.playback.borrow_mut().1 = more.then(|| {
                    json!({
                        "method":"favorites", "args":[args], "cursor":next
                    })
                });
                state.has_next.set(more);
                state.next_page.set(page_num + 1);
                *state.cursor.borrow_mut() = next;

                if more {
                    let f = state.clone();
                    let btn = pill_button(&state.shell.tr("加载更多"), move || {
                        f.empty_streak.set(0);
                        f.load_next(true);
                    });
                    state.footer.append(&btn);
                    if page_num == 1 {
                        let weak = Rc::downgrade(&state);
                        glib::idle_add_local_once(move || {
                            if let Some(f) = weak.upgrade() {
                                let adj = f.page.scroll.vadjustment();
                                if adj.upper() <= adj.page_size() + 48.0 {
                                    f.load_next(false);
                                }
                            }
                        });
                    }
                } else if state.total_shown.get() == 0 {
                    state.footer.append(&dim_label(&state.shell.tr("暂无内容")));
                } else {
                    let done = state
                        .shell
                        .tr("· 已经到底了 · 共 {value0} 部{value1} ·")
                        .replace("{value0}", &state.total_shown.get().to_string())
                        .replace("{value1}", "");
                    state.footer.append(&dim_label(&done));
                }
            },
        );
    }
}
