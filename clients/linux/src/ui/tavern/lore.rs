use super::*;

// Keep the original entry IDs, extension fields and storage format. Only edited
// fields are replaced, and removal remains reversible until the page is saved.
pub(super) struct Book {
    entries: Vec<(String, Value)>,
    removed: HashSet<usize>,
    mapped: bool,
}

impl Book {
    fn read(value: &Value) -> Self {
        let entries = match value {
            Value::Object(map) => map.iter().map(|(k, v)| (k.clone(), v.clone())).collect(),
            _ => rows(value)
                .iter()
                .enumerate()
                .map(|(i, v)| (i.to_string(), v.clone()))
                .collect(),
        };
        Self {
            entries,
            removed: HashSet::new(),
            mapped: value.is_object(),
        }
    }

    fn add(&mut self) -> usize {
        let index = self.entries.len();
        let used: HashSet<_> = self.entries.iter().map(|(key, _)| key.as_str()).collect();
        let id = (index..)
            .map(|i| i.to_string())
            .find(|key| !used.contains(key.as_str()))
            .unwrap();
        self.entries
            .push((id, json!({"keys":[],"content":"","enabled":true})));
        index
    }

    pub(super) fn snapshot(&self) -> Option<Value> {
        let kept = self
            .entries
            .iter()
            .enumerate()
            .filter(|(i, _)| !self.removed.contains(i))
            .map(|(_, entry)| entry);
        if !kept.clone().any(|(_, value)| value.is_object()) {
            return None;
        }
        Some(if self.mapped {
            Value::Object(kept.cloned().collect())
        } else {
            Value::Array(kept.map(|(_, value)| value.clone()).collect())
        })
    }
}

fn keyword_field(entry: &Value) -> &'static str {
    if entry.get("keys").is_none() && entry.get("key").is_some() {
        "key"
    } else {
        "keys"
    }
}

fn text_field(body: &gtk::Box, caption: &str, height: i32) -> gtk::TextBuffer {
    let field = gtk::TextView::builder()
        .wrap_mode(gtk::WrapMode::WordChar)
        .accepts_tab(false)
        .build();
    let heading = label(caption);
    heading.set_mnemonic_widget(Some(&field));
    body.append(&heading);
    body.append(
        &gtk::ScrolledWindow::builder()
            .child(&field)
            .has_frame(true)
            .min_content_height(height)
            .build(),
    );
    field.buffer()
}

pub(super) fn editor(shell: &Shell, body: &gtk::Box, source: &Value) -> Rc<RefCell<Book>> {
    let mut book = Book::read(source);
    if !book.entries.iter().any(|(_, v)| v.is_object()) {
        book.add();
    }
    let title = shell.tr("世界书词条");
    let names = gtk::StringList::new(&[]);
    for (index, (_, value)) in book.entries.iter().enumerate() {
        let text = value["comment"]
            .as_str()
            .or_else(|| value["content"].as_str())
            .unwrap_or("");
        let excerpt: String = text.lines().next().unwrap_or("").chars().take(26).collect();
        names.append(&format!(
            "{} · {}",
            index + 1,
            if excerpt.is_empty() { &title } else { &excerpt }
        ));
    }
    let book = Rc::new(RefCell::new(book));
    let header = row(8);
    let picker = gtk::DropDown::new(Some(names.clone()), gtk::Expression::NONE);
    picker.set_hexpand(true);
    picker.update_property(&[gtk::accessible::Property::Label(&title)]);
    header.append(&picker);
    let add = gtk::Button::with_label(&shell.tr("新世界书词条"));
    header.append(&add);
    body.append(&header);
    let fields = column(6);
    let enabled = gtk::CheckButton::with_label(&shell.tr("启用"));
    fields.append(&enabled);
    let keywords = text_field(&fields, &shell.tr("关键词（每行一个）"), 60);
    let content = text_field(&fields, &shell.tr("内容"), 150);
    body.append(&fields);
    let remove = gtk::CheckButton::with_label(&shell.tr("移除"));
    body.append(&remove);

    // A single editor is reused even for imported books with thousands of entries.
    let active = Rc::new(Cell::new(None::<usize>));
    for (buffer, is_keywords) in [(&keywords, true), (&content, false)] {
        let (book, active) = (book.clone(), active.clone());
        buffer.connect_changed(move |buffer| {
            let Some(index) = active.get() else {
                return;
            };
            let mut book = book.borrow_mut();
            let entry = &mut book.entries[index].1;
            let text = buffer.text(&buffer.start_iter(), &buffer.end_iter(), true);
            if is_keywords {
                let key = keyword_field(entry);
                entry[key] = Value::Array(
                    text.lines()
                        .filter(|v| !v.trim().is_empty())
                        .map(|v| json!(v))
                        .collect(),
                );
            } else {
                entry["content"] = json!(text.as_str());
            }
        });
    }
    {
        let (book, active) = (book.clone(), active.clone());
        enabled.connect_toggled(move |check| {
            let Some(index) = active.get() else {
                return;
            };
            let mut book = book.borrow_mut();
            let entry = &mut book.entries[index].1;
            if entry.get("disable").is_some() {
                entry["disable"] = json!(!check.is_active());
            }
            if entry.get("enabled").is_some() || entry.get("disable").is_none() {
                entry["enabled"] = json!(check.is_active());
            }
        });
    }
    {
        let (book, active, fields) = (book.clone(), active.clone(), fields.clone());
        remove.connect_toggled(move |check| {
            let Some(index) = active.get() else {
                return;
            };
            let mut book = book.borrow_mut();
            if check.is_active() {
                book.removed.insert(index);
            } else {
                book.removed.remove(&index);
            }
            fields.set_sensitive(!check.is_active());
        });
    }
    let state = book.clone();
    let load = move |picker: &gtk::DropDown| {
        active.set(None);
        let index = picker.selected() as usize;
        let book = state.borrow();
        let Some((_, entry)) = book.entries.get(index) else {
            return;
        };
        let removed = book.removed.contains(&index);
        fields.set_sensitive(entry.is_object() && !removed);
        remove.set_active(removed);
        enabled.set_active(entry["enabled"] != false && entry["disable"] != true);
        keywords.set_text(
            &rows(&entry[keyword_field(entry)])
                .iter()
                .filter_map(Value::as_str)
                .collect::<Vec<_>>()
                .join("\n"),
        );
        content.set_text(&string(entry, "content"));
        active.set(Some(index));
    };
    load(&picker);
    picker.connect_selected_notify(load);
    let state = book.clone();
    add.connect_clicked(move |_| {
        let index = state.borrow_mut().add();
        names.append(&format!("{} · {title}", index + 1));
        picker.set_selected(index as u32);
    });
    book
}
