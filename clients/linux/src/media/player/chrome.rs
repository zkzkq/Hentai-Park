use super::*;
use std::time::Instant;

pub(super) struct Chrome {
    stage: glib::WeakRef<gtk::Overlay>,
    body: glib::WeakRef<gtk::Box>,
    panel: glib::WeakRef<gtk::Box>,
    picture: glib::WeakRef<gtk::Picture>,
    hover: gtk::EventControllerMotion,
    activity: Rc<Cell<Instant>>,
    overlay: Cell<bool>,
}

impl Chrome {
    pub(super) fn install(
        stage: &gtk::Overlay,
        body: &gtk::Box,
        panel: &gtk::Box,
        picture: &gtk::Picture,
    ) -> Self {
        let activity = Rc::new(Cell::new(Instant::now()));
        let hover = gtk::EventControllerMotion::new();
        panel.add_controller(hover.clone());
        let motion = gtk::EventControllerMotion::new();
        let (t, bar) = (activity.clone(), panel.downgrade());
        motion.connect_motion(move |_, _, _| {
            t.set(Instant::now());
            if let Some(bar) = bar.upgrade() {
                bar.set_visible(true);
            }
        });
        body.add_controller(motion);
        let keys = gtk::EventControllerKey::new();
        keys.set_propagation_phase(gtk::PropagationPhase::Capture);
        let (t, bar) = (activity.clone(), panel.downgrade());
        keys.connect_key_pressed(move |_, _, _, _| {
            t.set(Instant::now());
            if let Some(bar) = bar.upgrade() {
                bar.set_visible(true);
            }
            glib::Propagation::Proceed
        });
        body.add_controller(keys);
        Self {
            stage: stage.downgrade(),
            body: body.downgrade(),
            panel: panel.downgrade(),
            picture: picture.downgrade(),
            activity,
            hover,
            overlay: Cell::new(false),
        }
    }

    pub(super) fn set_fullscreen(&self, full: bool) {
        let (Some(stage), Some(body), Some(panel)) = (
            self.stage.upgrade(),
            self.body.upgrade(),
            self.panel.upgrade(),
        ) else {
            return;
        };
        if self.overlay.replace(full) == full {
            return;
        }
        self.activity.set(Instant::now());
        if full {
            body.remove(&panel);
            panel.set_valign(gtk::Align::End);
            panel.add_css_class("osd");
            stage.add_overlay(&panel);
            if let Some(picture) = self.picture.upgrade() {
                picture.grab_focus();
            }
        } else {
            stage.remove_overlay(&panel);
            panel.remove_css_class("osd");
            panel.set_valign(gtk::Align::Fill);
            body.append(&panel);
        }
        panel.set_visible(true);
    }

    pub(super) fn update_visibility(&self, playing: bool) {
        if !self.overlay.get() {
            return;
        }
        let Some(panel) = self.panel.upgrade() else {
            return;
        };
        if !playing || self.hover.contains_pointer() || panel.focus_child().is_some() {
            self.activity.set(Instant::now());
        }
        panel.set_visible(self.activity.get().elapsed() < Duration::from_secs(3));
    }
}
