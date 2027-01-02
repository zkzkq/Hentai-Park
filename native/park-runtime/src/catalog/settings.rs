use super::*;
use crate::SourceState;
use serde_json::{json, Map};

impl SourceCatalog {
    /// 只返回声明的配置；保密项只报告是否已设置。与插件安装、脚本状态刷新和恢复共用文件锁。
    pub fn source_options(
        &self,
        key: &str,
        change: Option<(&str, Value)>,
        management: bool,
        call: Invocation,
    ) -> Result<Value, Error> {
        let _guard = self.lock(change.is_some(), &call)?;
        let entries = if management {
            self.registered()?
        } else {
            self.installed()?
        };
        let entry = entries
            .into_iter()
            .find(|row| row.key == key)
            .ok_or(Error::Config)?;
        let manifest = installed_manifest(
            &self.root,
            key,
            &entry.sha256,
            &self.polyfills,
            call.clone(),
        )?;
        let options = manifest["settings"].as_array().ok_or(Error::Config)?;
        let mut state = SourceState::open(&self.root, key)?;
        if let Some((name, value)) = change {
            let spec = options
                .iter()
                .find(|row| row["key"] == name)
                .ok_or(Error::Config)?;
            if name == "managedAccount" && manifest["account"]["managedAccount"] == true {
                return Err(Error::Unsupported);
            }
            let valid = match spec["type"].as_str().unwrap_or("text") {
                "switch" => value.is_boolean(),
                "select" => spec["values"]
                    .as_array()
                    .is_some_and(|rows| rows.iter().any(|row| row["value"] == value)),
                "text" | "password" => value.as_str().is_some_and(|text| text.len() <= 262144),
                _ => false,
            };
            if name == "siteEndpointOrder" && value != "" && spec["endpoints"].is_array() {
                let keys: Vec<_> = value.as_str().ok_or(Error::Config)?.split(',').collect();
                let declared = spec["endpoints"].as_array().ok_or(Error::Config)?;
                if keys.len() > declared.len()
                    || keys.iter().enumerate().any(|(i, key)| {
                        keys[..i].contains(key)
                            || !declared.iter().any(|e| e["key"].as_str() == Some(*key))
                    })
                {
                    return Err(Error::Config);
                }
            }
            if !valid {
                return Err(Error::Config);
            }
            match name {
                "siteCookieImport" => {
                    let text = value.as_str().ok_or(Error::Config)?;
                    let domains = park_storage::cookies::declared_domains(&manifest);
                    let target = [&manifest["homepage"], &manifest["media"]["origin"]]
                        .into_iter()
                        .filter_map(|value| url::Url::parse(value.as_str()?).ok())
                        .find(|url| {
                            park_net::public_https(url)
                                && park_net::authorize(url, &domains).is_ok()
                        })
                        .ok_or(Error::Config)?;
                    self.sessions
                        .partition(key, park_net::Purpose::Source)?
                        .import_cookie_header(&target, &domains, text)
                        .map_err(|error| match error {
                            park_net::Error::Blocked => Error::Config,
                            other => Error::from(other),
                        })?;
                }
                "siteUserAgent" | "siteRequestHeaders" => {
                    let mut settings = state.snapshot()["settings"].clone();
                    settings[name] = value.clone();
                    crate::native_host::site_headers(&settings)?;
                    state.set_option(name, value, &call)?;
                }
                _ => state.set_option(name, value, &call)?,
            }
            self.warm.invalidate(key);
        }
        let settings = &state.snapshot()["settings"];
        let mut values = Map::new();
        let mut configured = Vec::new();
        for option in options {
            let name = option["key"].as_str().ok_or(Error::Config)?;
            if let Some(value) = settings.get(name) {
                if option["type"] == "password" || option["secret"] == true {
                    if value.as_str().is_some_and(|text| !text.is_empty()) {
                        configured.push(name);
                    }
                } else {
                    values.insert(name.to_owned(), value.clone());
                }
            }
        }
        if !values.contains_key("siteEndpointOrder") {
            if let Some(host) = manifest["network"]["legacySetting"]
                .as_str()
                .and_then(|k| settings[k].as_str())
            {
                if let Some(row) = manifest["network"]["endpoints"]
                    .as_array()
                    .and_then(|rows| {
                        rows.iter()
                            .find(|row| row["origin"] == format!("https://{host}"))
                    })
                {
                    values.insert("siteEndpointOrder".into(), row["key"].clone());
                }
            }
        }
        Ok(json!({"values":values,"configured":configured}))
    }
}

/// Rebind only fields that explicitly referred to the public browsing endpoint.
/// Login and independent API/CDN declarations always retain their original policy.
pub fn bind_public_endpoint(manifest: &mut Value, selected: &str) {
    let Some(endpoints) = manifest["network"]["endpoints"]
        .as_array()
        .filter(|e| e.len() > 1)
    else {
        return;
    };
    if manifest["network"]["purpose"] == "api" {
        return;
    }
    let Some(origin) = endpoints
        .iter()
        .find(|e| e["key"] == selected)
        .and_then(|e| e["origin"].as_str())
        .map(str::to_owned)
    else {
        return;
    };
    let Some(home) = manifest["homepage"]
        .as_str()
        .and_then(|h| url::Url::parse(h).ok())
    else {
        return;
    };
    let old = home.origin().ascii_serialization();
    if !endpoints.iter().any(|e| e["origin"] == old) {
        return;
    }
    let domains = park_storage::cookies::declared_domains(manifest);
    let Ok(url) = url::Url::parse(&origin) else {
        return;
    };
    if !park_net::public_https(&url) || park_net::authorize(&url, &domains).is_err() {
        return;
    }
    if manifest["homepage"] == old || manifest["homepage"] == format!("{old}/") {
        manifest["homepage"] = json!(origin);
    }
    for field in ["network", "media", "imageNetwork"] {
        if manifest[field]["origin"] == old {
            manifest[field]["origin"] = json!(origin);
        }
    }
    if manifest["imageHeaders"]["Referer"] == format!("{old}/") {
        manifest["imageHeaders"]["Referer"] = json!(format!("{origin}/"));
    }
}

impl SourceCatalog {
    pub(super) fn selected_endpoint(&self, key: &str, manifest: &mut Value) -> Result<(), Error> {
        let Some(entries) = manifest["network"]["endpoints"]
            .as_array()
            .filter(|a| a.len() > 1)
        else {
            return Ok(());
        };
        let state = SourceState::open(&self.root, key)?;
        let settings = &state.snapshot()["settings"];
        let preferred = settings["siteEndpointOrder"].as_str();
        let legacy = manifest["network"]["legacySetting"]
            .as_str()
            .and_then(|k| settings[k].as_str());
        let selected = if let Some(saved) = preferred {
            saved
                .split(',')
                .find(|name| entries.iter().any(|e| e["key"] == *name))
        } else {
            legacy
                .and_then(|host| {
                    entries
                        .iter()
                        .find(|e| e["origin"] == format!("https://{host}"))
                })
                .and_then(|e| e["key"].as_str())
        };
        if let Some(selected) = selected.map(str::to_owned) {
            bind_public_endpoint(manifest, &selected);
        }
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn public_routes_do_not_move_login_or_independent_api_origins() {
        let mut m = json!({
            "homepage":"https://example.com/", "domains":["example.com"],
            "network":{"origin":"https://example.com","endpoints":[
                {"key":"main","origin":"https://example.com"},
                {"key":"other","origin":"https://other.example.com"},
                {"key":"invalid","origin":"https://other.invalid"}
            ]},
            "account":{"loginUrl":"https://example.com/login"},
            "media":{"origin":"https://media.example.com"},
            "imageHeaders":{"Referer":"https://example.com/"}
        });
        let original = m.clone();
        bind_public_endpoint(&mut m, "invalid");
        assert_eq!(m, original);
        m["network"]["purpose"] = json!("api");
        bind_public_endpoint(&mut m, "other");
        assert_eq!(m["homepage"], original["homepage"]);
        m["network"]["purpose"] = json!("browse");
        bind_public_endpoint(&mut m, "other");
        assert_eq!(m["homepage"], "https://other.example.com");
        assert_eq!(m["imageHeaders"]["Referer"], "https://other.example.com/");
        assert_eq!(m["account"], original["account"]);
        assert_eq!(m["media"], original["media"]);
    }
}
