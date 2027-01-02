use gtk::{gdk, gio, glib, prelude::*};
use std::cell::{Cell, RefCell};

thread_local! {
    static PROVIDER: RefCell<Option<gtk::CssProvider>> = const { RefCell::new(None) };
    static THEME_MODE: Cell<i64> = const { Cell::new(0) };
    static APPLYING: Cell<bool> = const { Cell::new(false) };
    static PORTAL_SETTINGS: RefCell<Option<gio::Settings>> = const { RefCell::new(None) };
    static PORTAL_DARK: Cell<Option<bool>> = const { Cell::new(None) };
    static PORTAL_SIGNALLED: Cell<bool> = const { Cell::new(false) };
    static PORTAL_SUBSCRIPTION: RefCell<Option<gio::SignalSubscription>> =
        const { RefCell::new(None) };
}

fn parse_portal_color_scheme(variant: &glib::Variant) -> Option<bool> {
    let mut current = variant.clone();
    while let Some(inner) = current.as_variant() {
        current = inner;
    }
    match current.get::<u32>()? {
        1 => Some(true),
        0 | 2 => Some(false),
        _ => None,
    }
}

fn detect_explicit_system_dark(settings: &gtk::Settings) -> Option<bool> {
    // Once the XDG Desktop Portal answers, treat its color-scheme as authoritative (like libadwaita).
    if let Some(dark) = PORTAL_DARK.with(Cell::get) {
        return Some(dark);
    }
    let gnome_dark = PORTAL_SETTINGS.with(|slot| {
        slot.borrow().as_ref().and_then(|gs| {
            let scheme = gs.string("color-scheme");
            match scheme.as_str() {
                "prefer-dark" => Some(true),
                "prefer-light" => Some(false),
                _ => None,
            }
        })
    });
    if let Some(dark) = gnome_dark {
        return Some(dark);
    }
    let name = settings
        .property::<Option<String>>("gtk-theme-name")
        .unwrap_or_default()
        .to_ascii_lowercase();
    if name.contains("dark") {
        return Some(true);
    }
    None
}

fn install_portal_listener() {
    glib::spawn_future_local(async move {
        let Ok(connection) = gio::bus_get_future(gio::BusType::Session).await else {
            return;
        };
        let subscription = connection.subscribe_to_signal(
            Some("org.freedesktop.portal.Desktop"),
            Some("org.freedesktop.portal.Settings"),
            Some("SettingChanged"),
            Some("/org/freedesktop/portal/desktop"),
            Some("org.freedesktop.appearance"),
            gio::DBusSignalFlags::NONE,
            |signal| {
                if let Some((namespace, key, value)) =
                    signal.parameters.get::<(String, String, glib::Variant)>()
                {
                    if namespace == "org.freedesktop.appearance" && key == "color-scheme" {
                        if let Some(dark) = parse_portal_color_scheme(&value) {
                            PORTAL_SIGNALLED.with(|flag| flag.set(true));
                            PORTAL_DARK.with(|slot| slot.set(Some(dark)));
                            if THEME_MODE.with(Cell::get) == 0 {
                                apply(0);
                            }
                        }
                    }
                }
            },
        );
        PORTAL_SUBSCRIPTION.with(|slot| *slot.borrow_mut() = Some(subscription));

        let params = ("org.freedesktop.appearance", "color-scheme").to_variant();
        let reply = match connection
            .call_future(
                Some("org.freedesktop.portal.Desktop"),
                "/org/freedesktop/portal/desktop",
                "org.freedesktop.portal.Settings",
                "ReadOne",
                Some(&params),
                None,
                gio::DBusCallFlags::NONE,
                2000,
            )
            .await
        {
            Ok(value) => Ok(value),
            Err(_) => {
                connection
                    .call_future(
                        Some("org.freedesktop.portal.Desktop"),
                        "/org/freedesktop/portal/desktop",
                        "org.freedesktop.portal.Settings",
                        "Read",
                        Some(&params),
                        None,
                        gio::DBusCallFlags::NONE,
                        2000,
                    )
                    .await
            }
        };
        if let Ok(value) = reply {
            if value.n_children() > 0 && !PORTAL_SIGNALLED.with(Cell::get) {
                if let Some(dark) = parse_portal_color_scheme(&value.child_value(0)) {
                    PORTAL_DARK.with(|slot| slot.set(Some(dark)));
                    if THEME_MODE.with(Cell::get) == 0 {
                        apply(0);
                    }
                }
            }
        }
    });
}

pub fn install(theme_mode: i64) {
    PROVIDER.with(|slot| {
        let mut guard = slot.borrow_mut();
        if guard.is_none() {
            let provider = gtk::CssProvider::new();
            if let Some(display) = gdk::Display::default() {
                gtk::style_context_add_provider_for_display(
                    &display,
                    &provider,
                    gtk::STYLE_PROVIDER_PRIORITY_APPLICATION,
                );
            }
            *guard = Some(provider);

            // Observe GNOME color-scheme changes dynamically when portal is unavailable.
            if let Some(schema) = gio::SettingsSchemaSource::default()
                .and_then(|src| src.lookup("org.gnome.desktop.interface", true))
            {
                if schema.has_key("color-scheme") {
                    let gs = gio::Settings::new("org.gnome.desktop.interface");
                    gs.connect_changed(Some("color-scheme"), |_, _| {
                        if PORTAL_DARK.with(Cell::get).is_none() && THEME_MODE.with(Cell::get) == 0 {
                            apply(0);
                        }
                    });
                    PORTAL_SETTINGS.with(|p| *p.borrow_mut() = Some(gs));
                }
            }
            install_portal_listener();
            if let Some(settings) = gtk::Settings::default() {
                settings.connect_gtk_theme_name_notify(|_| {
                    if !APPLYING.with(Cell::get) && THEME_MODE.with(Cell::get) == 0 {
                        apply(0);
                    }
                });
                settings.connect_gtk_application_prefer_dark_theme_notify(|_| {
                    if !APPLYING.with(Cell::get) && THEME_MODE.with(Cell::get) == 0 {
                        apply(0);
                    }
                });
            }
        }
    });
    apply(theme_mode);
}

pub fn apply(theme_mode: i64) {
    THEME_MODE.with(|m| m.set(theme_mode));
    let dark = if let Some(settings) = gtk::Settings::default() {
        APPLYING.with(|a| a.set(true));
        let is_dark = match theme_mode {
            1 => {
                settings.set_gtk_application_prefer_dark_theme(false);
                false
            }
            2 => {
                settings.set_gtk_application_prefer_dark_theme(true);
                true
            }
            _ => match detect_explicit_system_dark(&settings) {
                Some(explicit) => {
                    settings.set_gtk_application_prefer_dark_theme(explicit);
                    explicit
                }
                None => {
                    settings.reset_property("gtk-application-prefer-dark-theme");
                    settings.property::<bool>("gtk-application-prefer-dark-theme")
                }
            },
        };
        APPLYING.with(|a| a.set(false));
        is_dark
    } else {
        theme_mode != 1
    };
    let css = build_css(dark);
    PROVIDER.with(|slot| {
        if let Some(provider) = slot.borrow().as_ref() {
            provider.load_from_string(&css);
        }
    });
}

fn build_css(dark: bool) -> String {
    let (
        surface,
        workspace,
        card,
        high,
        highest,
        on_surface,
        on_variant,
        outline,
        accent,
        accent_hover,
        accent_fg,
        accent_soft,
        accent_soft_fg,
        danger,
        danger_soft,
        toast_bg,
        toast_fg,
        shadow,
    ) = if dark {
        (
            "#11100F",
            "#181715",
            "#1E1D1A",
            "#272522",
            "#312F2B",
            "#ECE9E3",
            "#A39E94",
            "#34322E",
            "#D97757",
            "#E38768",
            "#18120F",
            "rgba(217, 119, 87, 0.22)",
            "#F3B29B",
            "#E56B6F",
            "rgba(229, 107, 111, 0.18)",
            "#2B2926",
            "#F5F2EC",
            "rgba(0, 0, 0, 0.45)",
        )
    } else {
        (
            "#F5F3EF",
            "#FAF9F6",
            "#FFFFFF",
            "#EAE7E1",
            "#DCD8D0",
            "#1F1E1C",
            "#625E57",
            "#E0DCD4",
            "#B54F31",
            "#A3462B",
            "#FFFFFF",
            "rgba(201, 100, 66, 0.14)",
            "#A34829",
            "#C63D3D",
            "rgba(198, 61, 61, 0.12)",
            "#242220",
            "#FAF8F5",
            "rgba(31, 30, 28, 0.16)",
        )
    };

    format!(
        r#"
window,
.background {{
    background-color: {surface};
    color: {on_surface};
}}

headerbar {{
    background-color: {surface};
    color: {on_surface};
    border-bottom: 1px solid {outline};
    box-shadow: none;
    padding: 4px 8px;
}}

.park-nav-bar {{
    background-color: {surface};
    padding: 6px 12px;
    border-bottom: 1px solid {outline};
}}

.park-sidebar {{
    background-color: {surface};
    padding: 10px 8px;
}}

.park-sidebar-section {{
    color: {on_variant};
    font-size: 11px;
    font-weight: 600;
    padding: 8px 12px 2px 12px;
}}

button.park-sidebar-row {{
    border-radius: 10px;
    padding: 7px 12px;
    min-height: 36px;
    background-color: transparent;
    color: {on_surface};
    border: 1px solid transparent;
    font-weight: 500;
}}

button.park-sidebar-row:hover:not(:disabled) {{
    background-color: {high};
}}

button.park-sidebar-active {{
    background-color: {accent_soft};
    color: {accent_soft_fg};
    font-weight: 600;
}}

button.park-sidebar-active:hover:not(:disabled) {{
    background-color: {accent_soft};
    border-color: {accent_soft_fg};
}}

.park-directory-grid > flowboxchild {{
    padding: 0;
    margin: 0;
}}

button.park-directory-item {{
    background-color: {card};
    color: {on_surface};
    border: 1px solid {outline};
    border-radius: 10px;
    padding: 10px 14px;
    min-height: 40px;
    font-weight: 500;
}}

button.park-directory-item:hover {{
    background-color: {high};
    border-color: {accent};
}}

checkbutton {{
    padding: 4px 0;
}}

window.park-fullscreen-video,
.park-video-picture {{
    background-color: black;
}}

.park-workspace {{
    background-color: {workspace};
}}

.park-onboarding progressbar text {{
    color: {on_variant};
}}

.park-onboarding progressbar progress,
.park-onboarding button.suggested-action,
.park-onboarding checkbutton check:checked {{
    background-image: none;
    background-color: {accent};
    border-color: {accent};
    color: {accent_fg};
}}

.park-onboarding button.suggested-action:hover {{
    background-color: {accent_hover};
}}

.park-onboarding checkbutton {{
    padding: 4px 0;
}}

button {{
    border-radius: 8px;
    min-height: 34px;
    transition: background-color 150ms ease, border-color 150ms ease;
}}

button.circular,
.circular {{
    border-radius: 999px;
}}

.linked > button {{
    border-radius: 0;
    margin-left: -1px;
}}

.linked > button:first-child {{
    margin-left: 0;
    border-top-left-radius: 8px;
    border-bottom-left-radius: 8px;
}}

.linked > button:last-child {{
    border-top-right-radius: 8px;
    border-bottom-right-radius: 8px;
}}

.linked > button:first-child:last-child {{
    border-radius: 8px;
}}

.card {{
    background-color: {card};
    color: {on_surface};
    border: 1px solid {outline};
    border-radius: 12px;
    padding: 10px 14px;
}}

.boxed-list {{
    background-color: {card};
    color: {on_surface};
    border: 1px solid {outline};
    border-radius: 12px;
}}

.boxed-list > row {{
    border-bottom: 1px solid {outline};
}}

.boxed-list > row:last-child {{
    border-bottom: none;
}}

.boxed-list > row:hover {{
    background-color: {high};
}}

.title,
.title-1 {{
    color: {on_surface};
    font-size: 24px;
    font-weight: 700;
}}

.title-2 {{
    color: {on_surface};
    font-size: 19px;
    font-weight: 700;
}}

.heading {{
    color: {on_surface};
    font-size: 14px;
    font-weight: 600;
}}

.caption {{
    color: {on_variant};
    font-size: 12px;
    font-weight: 500;
}}

.osd {{
    background-color: rgba(20, 19, 17, 0.84);
    color: #F4F1EA;
    border: 1px solid rgba(255, 255, 255, 0.14);
    border-radius: 10px;
    padding: 5px 10px;
}}

.osd label {{
    color: #F4F1EA;
}}

button.suggested-action {{
    background-image: none;
    background-color: {accent};
    color: {accent_fg};
    border: 1px solid {accent};
    font-weight: 600;
}}

button.suggested-action:hover {{
    background-color: {accent_hover};
    border-color: {accent_hover};
}}

button.suggested-action:disabled,
.park-onboarding button.suggested-action:disabled {{
    background-color: {high};
    border-color: {outline};
    color: {on_variant};
    box-shadow: none;
}}

button.park-pill {{
    border-radius: 999px;
    padding: 5px 14px;
    background-color: {high};
    color: {on_surface};
    border: 1px solid transparent;
    font-weight: 500;
}}

button.park-pill:hover {{
    background-color: {highest};
    border-color: {outline};
}}

button.park-tab-active {{
    background-color: {accent_soft};
    color: {accent_soft_fg};
    border: 1px solid {accent};
    font-weight: 600;
}}

button.park-tab-active:hover {{
    background-color: {accent_soft};
}}

flowbox.park-tags > flowboxchild {{
    padding: 0;
    margin: 0;
}}

button.park-action-tag, button.park-service {{
    border: none;
    box-shadow: none;
    background: {high};
    color: {on_surface};
    border-radius: 14px;
    padding: 4px 8px;
    min-height: 20px;
    font-size: 0.92em;
    font-weight: 500;
}}

button.park-action-tag {{
    background-color: {accent_soft};
    color: {accent_soft_fg};
    border: 1px solid transparent;
    border-radius: 999px;
    padding: 3px 10px;
    min-height: 24px;
    text-decoration-line: none;
}}

button.park-action-tag:hover {{
    border-color: {accent};
}}

button.park-service {{
    border-radius: 10px;
    min-height: 24px;
    padding: 5px 12px;
}}

button.park-reverse-picker {{
    border: 1px solid {outline};
    border-radius: 16px;
    background: {high};
    min-height: 150px;
    padding: 0;
}}

button.park-action-tag:hover, button.park-service:hover, button.park-reverse-picker:hover {{
    background: {highest};
}}

button.park-service:checked {{
    background: {accent};
    color: {accent_fg};
}}

button.park-action-tag:focus-visible, button.park-service:focus-visible,
button.park-chip:focus-visible, button.park-sidebar-row:focus-visible {{
    outline: 2px solid currentColor;
    outline-offset: -3px;
}}

button.park-chip {{
    border-radius: 999px;
    padding: 3px 11px;
    min-height: 26px;
    background-color: {high};
    color: {on_surface};
    border: 1px solid {outline};
    font-size: 0.92em;
}}

button.park-chip:hover {{
    background-color: {accent_soft};
    border-color: {accent};
    color: {accent_soft_fg};
}}

.park-badge {{
    border-radius: 6px;
    padding: 2px 7px;
    background-color: {high};
    color: {on_variant};
    font-size: 11px;
    font-weight: 600;
}}

.park-badge-accent {{
    border-radius: 6px;
    padding: 2px 8px;
    background-color: {accent_soft};
    color: {accent_soft_fg};
    font-size: 11px;
    font-weight: 600;
}}

button.park-card {{
    background-color: {card};
    color: {on_surface};
    border: 1px solid {outline};
    border-radius: 12px;
    padding: 8px;
    box-shadow: none;
}}

button.park-card:hover {{
    background-color: {high};
    border-color: {accent};
}}

.park-card-box {{
    background-color: {card};
    color: {on_surface};
    border: 1px solid {outline};
    border-radius: 12px;
    padding: 12px;
}}

.park-cover-frame {{
    background-color: {high};
    border: 1px solid {outline};
    border-radius: 10px;
}}

.park-placeholder {{
    background-color: {high};
    color: {on_variant};
    border: 1px solid {outline};
    border-radius: 10px;
    font-size: 28px;
}}

.park-card-title {{
    color: {on_surface};
    font-weight: 600;
    font-size: 13px;
}}

.park-card-meta {{
    color: {on_variant};
    font-size: 11px;
}}

.park-jacket {{
    border-radius: 9px;
    background-color: #e1ded7;
}}
.park-jacket .park-card-title {{
    font-family: serif;
    font-size: 17px;
    color: #262528;
}}
.park-jacket .park-card-meta {{
    font-size: 13px;
    color: #403d43;
}}

.park-action-group {{
    background-color: {card};
    border: 1px solid {outline};
    border-radius: 12px;
}}

.park-action-group > button {{
    padding: 10px 16px;
    min-height: 28px;
}}

.park-action-group > separator {{
    margin: 0 14px;
}}

.park-section {{
    background-color: {card};
    border: 1px solid {outline};
    border-radius: 14px;
    padding: 14px 16px;
}}

.park-filter-band {{
    background-color: {high};
    border-top: 1px solid {outline};
    border-radius: 0 0 10px 10px;
    padding: 10px 12px;
}}

.park-caption-strip {{
    background-color: {card};
    border: 1px solid {outline};
    border-radius: 10px;
    padding: 6px 12px;
    min-height: 52px;
}}

.park-media-toolbar {{
    min-height: 38px;
}}

.park-download-card {{
    border-bottom: 1px solid {outline};
    padding-bottom: 10px;
    margin-bottom: 4px;
}}

.park-download-card:last-child {{
    border-bottom: none;
    padding-bottom: 2px;
    margin-bottom: 0;
}}

.park-section-title {{
    color: {on_surface};
    font-size: 15px;
    font-weight: 600;
}}

.park-message-icon {{
    color: {accent};
}}

.park-audio-art {{
    color: {accent_soft_fg};
    background-color: {accent_soft};
    padding: 24px;
    border-radius: 16px;
}}

button.park-audio-play {{
    padding: 0;
    border-radius: 999px;
}}

.park-hero {{
    background-color: {card};
    border: 1px solid {outline};
    border-radius: 14px;
    padding: 16px;
}}

.park-hero-title {{
    color: {on_surface};
    font-size: 20px;
    font-weight: 600;
}}

.park-hero-title.park-compact-title {{
    font-size: 18px;
}}

button.park-title-toggle {{
    color: {accent};
    background: transparent;
    border: none;
    box-shadow: none;
    padding: 0;
}}

.park-shelf-header,
.park-site-row {{
    border-bottom: 1px solid {outline};
    padding-bottom: 4px;
}}

.park-shelf-header button.flat,
.park-site-row button.image-button {{
    color: {on_variant};
}}

.park-shelf-header button.park-shelf-title {{
    color: {on_surface};
    font-size: 16px;
    font-weight: 600;
    padding: 4px 8px;
}}

.park-shelf-header button.flat:hover,
.park-site-row button.flat:hover {{
    color: {accent_soft_fg};
    background-color: {accent_soft};
}}

.park-list-row {{
    background-color: {card};
    border: 1px solid {outline};
    border-radius: 10px;
    padding: 8px 12px;
}}

.park-list-row:hover {{
    background-color: {high};
    border-color: {accent};
}}

.park-toast {{
    background-color: {toast_bg};
    color: {toast_fg};
    border: 1px solid {outline};
    border-radius: 12px;
    padding: 8px 14px;
    box-shadow: 0 6px 20px {shadow};
}}

.park-toast label {{
    color: {toast_fg};
}}

.park-toast button {{
    background-image: none;
    background-color: {accent};
    color: {accent_fg};
    border-radius: 8px;
    padding: 3px 10px;
    font-weight: 600;
}}

.park-toast button label {{
    color: {accent_fg};
}}

.park-lock-overlay {{
    background-color: {workspace};
    color: {on_surface};
    padding: 32px;
}}

.park-privacy-overlay {{
    background-color: {workspace};
    color: {on_surface};
    font-size: 22px;
    font-weight: 700;
    letter-spacing: 0.02em;
}}

.park-reader-chrome {{
    background-color: rgba(20, 19, 17, 0.88);
    color: #ECE9E3;
    border: 1px solid rgba(255, 255, 255, 0.14);
    border-radius: 14px;
    padding: 8px 12px;
    box-shadow: 0 6px 22px rgba(0, 0, 0, 0.45);
}}

.park-reader-chrome label {{
    color: #ECE9E3;
}}

/* GTK themes can paint a light gradient over the dark reader chrome. */
.park-reader-chrome button,
.park-reader-chrome spinbutton,
.park-reader-chrome spinbutton text,
.park-reader-chrome popover contents {{
    background-image: none;
    background-color: #3F3D39;
    color: #F6F4EF;
    text-shadow: none;
    box-shadow: none;
}}

.park-reader-chrome button {{
    border: 1px solid rgba(255, 255, 255, 0.18);
}}

.park-reader-chrome button:hover:not(:disabled),
.park-reader-chrome button:checked {{
    background-color: #615B55;
    border-color: {accent};
}}

.park-reader-chrome button:checked {{
    box-shadow: inset 0 -2px #F6F4EF;
}}

.park-reader-chrome button:disabled {{
    color: #ADA9A3;
}}

.park-canvas-dark {{
    background-color: #0D0C0B;
    color: #ECE9E3;
}}

.park-danmaku {{
    background-color: rgba(15, 14, 13, 0.72);
    color: #F4F1EA;
    border-radius: 10px;
    padding: 6px 10px;
}}

.park-danmaku label {{
    color: #F4F1EA;
    font-size: 13px;
}}

button.park-danger,
.park-danger,
button.destructive-action,
.destructive-action {{
    color: {danger};
    background-color: {danger_soft};
    border: 1px solid {danger};
    font-weight: 600;
}}

button.park-danger:hover,
button.destructive-action:hover {{
    background-color: {danger};
    color: #FFFFFF;
}}

.park-bubble-user {{
    background-color: {accent_soft};
    color: {on_surface};
    border: 1px solid {accent};
    border-radius: 14px;
    padding: 10px 14px;
}}

.park-bubble-assistant {{
    background-color: {card};
    color: {on_surface};
    border: 1px solid {outline};
    border-radius: 14px;
    padding: 10px 14px;
}}

.park-footer {{
    padding: 12px 0;
    color: {on_variant};
}}

.park-menu-btn {{
    border-radius: 6px;
    padding: 6px 12px;
    background-color: transparent;
}}

.park-menu-btn:hover {{
    background-color: {high};
}}

entry,
searchentry,
passwordentry,
dropdown,
dropdown > button,
spinbutton,
spinbutton > entry {{
    border-radius: 8px;
    min-height: 34px;
}}

entry,
searchentry,
passwordentry {{
    background-color: {card};
    color: {on_surface};
    border: 1px solid {outline};
}}

entry:focus-within,
searchentry:focus-within,
passwordentry:focus-within {{
    border-color: {accent};
}}

progressbar trough {{
    background-color: {highest};
    border-radius: 999px;
    min-height: 6px;
}}

progressbar progress {{
    background-color: {accent};
    border-radius: 999px;
    min-height: 6px;
}}

separator {{
    background-color: {outline};
}}

gridview.park-library {{
    background: transparent;
    color: {on_surface};
}}

.park-ranking-row {{
    padding: 12px 4px;
}}

.park-ranking-rank {{
    color: {on_surface};
    font-size: 16px;
    font-weight: 600;
}}

.park-ranking-title {{
    color: {on_surface};
    font-size: 14px;
    font-weight: 600;
}}

.park-ranking-actions {{
    margin-top: 2px;
}}

label.error {{
    color: {danger};
}}

.dim-label {{
    opacity: 1;
    color: {on_variant};
}}
"#
    )
}
