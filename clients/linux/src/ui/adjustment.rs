use gtk::{glib, prelude::*};
use std::{cell::RefCell, rc::Rc, time::Duration};

pub(crate) struct AdjustmentHint {
    label: gtk::Label,
    timer: RefCell<Option<glib::SourceId>>,
    held: RefCell<Option<String>>,
}

impl AdjustmentHint {
    pub(crate) fn install(stage: &gtk::Overlay, top: i32) -> Rc<Self> {
        let label = gtk::Label::builder()
            .halign(gtk::Align::Center)
            .valign(gtk::Align::Start)
            .margin_top(top)
            .can_target(false)
            .visible(false)
            .build();
        label.add_css_class("osd");
        label.set_accessible_role(gtk::AccessibleRole::Status);
        stage.add_overlay(&label);
        Rc::new(Self {
            label,
            timer: RefCell::default(),
            held: RefCell::default(),
        })
    }

    pub(crate) fn show(self: &Rc<Self>, text: &str) {
        if let Some(timer) = self.timer.take() {
            timer.remove();
        }
        self.label.set_label(text);
        self.label.set_visible(true);
        let weak = Rc::downgrade(self);
        let timer = glib::timeout_add_local_once(Duration::from_millis(1100), move || {
            if let Some(hint) = weak.upgrade() {
                hint.timer.take();
                hint.restore();
            }
        });
        self.timer.replace(Some(timer));
    }

    pub(crate) fn hold(&self, text: Option<String>) {
        if text.is_some() {
            self.clear();
        }
        self.held.replace(text);
        if self.timer.borrow().is_none() {
            self.restore();
        }
    }

    pub(crate) fn clear(&self) {
        if let Some(timer) = self.timer.take() {
            timer.remove();
        }
        self.held.take();
        self.label.set_visible(false);
    }

    fn restore(&self) {
        if let Some(text) = self.held.borrow().as_deref() {
            self.label.set_label(text);
            self.label.set_visible(true);
        } else {
            self.label.set_visible(false);
        }
    }
}
