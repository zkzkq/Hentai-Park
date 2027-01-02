use super::*;

// Refresh the retained discovery page on return, without reloading its remote shelves.
pub(super) fn bind(shell: &Rc<Shell>, sites: &[Value], body: &gtk::Box) -> Rc<dyn Fn()> {
    let host = column(8);
    host.set_visible(false);
    body.append(&host);
    let host = host.downgrade();
    let scope = Scope::default();
    let stopped = scope.clone();
    body.connect_unmap(move |_| stopped.cancel());
    let sources: HashMap<_, _> = sites
        .iter()
        .map(|site| (string(site, "key"), string(site, "category")))
        .collect();
    let weak = Rc::downgrade(shell);
    let refresh = Rc::new(move || {
        let (Some(s), Some(host)) = (weak.upgrade(), host.upgrade()) else {
            return;
        };
        scope.cancel();
        if s.app.pref("showContinueShelf") == false {
            host.set_visible(false);
            clear(&host);
            return;
        }
        if !host.parent().is_some_and(|p| p.is_mapped()) {
            return;
        }
        let app = &s.app;
        let mut domains = park_ffi::discovery_domains(
            Vec::new(),
            app.pref_str("homeDimension"),
            app.pref_str("homeMedia"),
        );
        let hidden = app.hidden_domains();
        domains.retain(|d| !hidden.contains(d));
        let categories = app.pref("homeCategories");
        if !rows(&categories).is_empty() {
            domains.retain(|d| rows(&categories).contains(&json!(d)));
        }
        let (store, sources, covers) = (app.store.clone(), sources.clone(), scope.clone());
        scope.run(
            move |request| {
                store
                    .recent_work_summaries(&domains, &sources, &request)
                    .map_err(|_| "加载失败")
            },
            move |result| match result {
                Ok(items) => render(&s, &host, &covers, items),
                Err(_) => host.set_visible(false),
            },
        );
    });
    let on_map = refresh.clone();
    body.connect_map(move |_| on_map());
    refresh
}

fn render(s: &Rc<Shell>, host: &gtk::Box, covers: &Scope, mut items: Vec<Value>) {
    clear(host);
    host.set_visible(false);
    items.retain(|item| !browse::blocked(s, &string(item, "source"), item));
    if items.is_empty() {
        return;
    }
    let header = row(8);
    let title = section_heading(&s.tr("继续看"));
    let owner = s.clone();
    let all = button(&s.tr("查看全部"), move || owner.switch_tab(Tab::History));
    title.set_wrap_mode(gtk::pango::WrapMode::WordChar);
    title.set_halign(gtk::Align::Start);
    all.set_halign(gtk::Align::Start);
    header.append(&title);
    header.append(&all);
    let weak = header.downgrade();
    host.append(&responsive(&header, move |width, _| {
        if let Some(header) = weak.upgrade() {
            let natural = |w: &gtk::Widget| w.measure(gtk::Orientation::Horizontal, -1).1;
            let stacked = natural(title.upcast_ref()) + natural(all.upcast_ref()) + 8 > width;
            title.set_wrap(stacked);
            header.set_orientation(if stacked {
                gtk::Orientation::Vertical
            } else {
                gtk::Orientation::Horizontal
            });
        }
    }));
    let strip = row(12);
    let viewport = gtk::ScrolledWindow::builder()
        .child(&strip)
        .vscrollbar_policy(gtk::PolicyType::Never)
        .build();
    host.append(&viewport);
    let mut jobs = HashMap::<String, browse::Covers>::new();
    let mut playback = HashMap::<String, browse::ShortList>::new();
    for item in &items {
        if matches!(
            item["contentDomain"].as_str(),
            Some("shortvideo" | "aiDrama")
        ) {
            playback
                .entry(string(item, "source"))
                .or_default()
                .borrow_mut()
                .0
                .push(item.clone());
        }
    }
    for item in &items {
        let source = string(item, "source");
        if matches!(source.as_str(), "local" | "tavern-session") {
            let (owner, id, title) = (s.clone(), string(item, "id"), string(item, "title"));
            let open = button(&title, {
                let title = title.clone();
                move || {
                    if source == "local" {
                        let key = ChapterKey {
                            source: source.clone(),
                            work_id: id.clone(),
                            chapter_id: "_".into(),
                        };
                        offline_reader(&owner.window, owner.app.clone(), key, title.clone());
                    } else {
                        tavern::session(owner.clone(), id.clone(), &title);
                    }
                }
            });
            strip.append(&open);
            continue;
        }
        let site = Rc::new(
            json!({"key":source,"category":item["contentDomain"],"type":item["mediaKind"]}),
        );
        let (w, h) = browse::card_dimensions(&site, std::slice::from_ref(item));
        let card = browse::build_work_card(
            s,
            &site,
            item,
            w * 152 / h,
            152,
            false,
            jobs.entry(source.clone()).or_default(),
            playback.entry(source).or_default(),
        );
        strip.append(&card);
    }
    host.set_visible(true);
    for (source, queue) in jobs {
        browse::load_source_covers(&s.app, covers, source, queue, Default::default());
    }
}
