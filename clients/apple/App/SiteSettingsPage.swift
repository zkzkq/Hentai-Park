import ParkCore
import SwiftUI

@MainActor struct SiteSettingsPage: View {
  let session: ProgressSession
  let library: SourceLibrary
  let site: (key: String, name: String?)
  let management: Bool
  let locale: String
  let tr: (String) -> String
  var changed: (() -> Void)? = nil
  var signedIn: (() -> Void)? = nil
  init(session: ProgressSession, library: SourceLibrary, site: InstalledSite, locale: String,
       tr: @escaping (String) -> String, changed: (() -> Void)? = nil, signedIn: (() -> Void)? = nil) {
    self.session = session; self.library = library; self.site = (site.key, site.name)
    self.locale = locale; self.tr = tr; self.changed = changed; self.signedIn = signedIn
    management = false
  }
  init(session: ProgressSession, library: SourceLibrary, managed: ProgressSession.ManagedSite,
       locale: String, tr: @escaping (String) -> String) {
    self.session = session; self.library = library; self.site = (managed.id, managed.name)
    self.locale = locale; self.tr = tr; management = true
  }
  @Environment(\.dismiss) private var dismiss
  @Environment(\.privacyObscured) private var obscured
  @State private var settings: SiteSettings?
  @State private var state: SiteOptionState?
  @State private var account: SiteAccount?
  @State private var signingIn = false
  @State private var confirmingSignOut = false
  @State private var values = [String: String]()
  @State private var editing: PluginOption?
  @State private var draft = ""
  @State private var importedCookies = false
  @State private var error: String?
  @State private var attempt = 0
  @State private var operation: Task<Void, Never>?
  @State private var savingSwitch = false

  var body: some View {
    VStack(alignment: .leading, spacing: 0) {
      ParkSubpageHeader(title: settings?.name ?? site.name ?? site.key, backLabel: tr("返回"), back: {
        guard operation == nil else { return }
        if signingIn { signingIn = false; values = [:] }
        else if editing != nil { editing = nil; draft = "" }
        else { dismiss() }
      })
      if let error {
        Text(tr(error)).padding(.horizontal)
        if settings == nil { Button(tr("重试")) { attempt += 1 }.buttonStyle(ParkGlassPillButtonStyle()).padding(.horizontal) }
      }
      if let settings {
        if signingIn, let form = settings.login { login(form, settings) }
        else if let editing { editor(editing, settings) }
        else { overview(settings) }
      } else if error == nil { ParkPageLoading() }
      if operation != nil && !savingSwitch { ProgressView().padding() }
    }
    .parkPageSurface()
    .disabled(operation != nil && !savingSwitch)
      .allowsHitTesting(!savingSwitch).interactiveDismissDisabled(operation != nil)
    #if os(macOS)
    .frame(minWidth: 520, idealWidth: 620, minHeight: 380, idealHeight: 500)
    #endif
    .opacity(obscured ? 0 : 1).accessibilityHidden(obscured)
    .task(id: attempt) {
      do {
        let result = try await session.siteSettings(library, source: site.key, locale: locale, management: management)
        try Task.checkCancellation()
        settings = result; state = result.state; account = result.account; error = nil
      } catch { if !Task.isCancelled { self.error = siteMessage(error) } }
    }.onDisappear {
      operation?.cancel(); operation = nil; values = [:]; draft = ""
    }.alert(tr("退出登录"), isPresented: $confirmingSignOut) {
      Button(tr("取消"), role: .cancel) {}
      Button(tr("确定"), role: .destructive) {
        perform {
          try await session.signOut(library, source: site.key)
          account = nil; importedCookies = false; changed?()
        }
      }
    }
  }

  private func overview(_ settings: SiteSettings) -> some View {
    let options = settings.options.filter { !management || (!$0.isPrivate && $0.key != "managedAccount") }
    return List {
      if !management {
        SiteDiagnosticButton(session: session, library: library, keys: [site.key], tr: tr,
          names: [site.key: site.name ?? site.key],
          review: { order in
            draft = order
            editing = options.first { $0.key == "siteEndpointOrder" }
          })
      }
      if !management, let form = settings.login {
        Section(header: Text(tr("站点账号"))) {
          if let account, account.loggedIn {
            Text(account.name.isEmpty ? tr("已登录") : account.name)
            Button(tr("退出登录")) { confirmingSignOut = true }
          } else if !(form.fields ?? []).isEmpty {
            Button(tr("登录")) { error = nil; values = [:]; signingIn = true }
          }
        }
      }
      if !options.isEmpty {
        Section(header: Text(tr("站点设置"))) {
          ForEach(options) { option in
            let label = settings.localized(option.label ?? option.key)
            let value = state?.values[option.key] ?? option.defaultValue
            if option.type == "switch" {
              Toggle(label, isOn: Binding(get: { value == .flag(true) }, set: { save(option, .flag($0)) }))
                .disabled(option.key == "managedAccount" && settings.login?.managedAccount == true)
            } else {
              Button {
                error = nil; draft = option.isPrivate ? "" : value?.fieldText ?? ""; editing = option
              } label: {
                VStack(alignment: .leading) {
                  Text(label)
                  if option.key == "siteCookieImport" {
                    if importedCookies { Text(tr("已导入")).font(.caption) }
                  } else if option.isPrivate {
                    Text(state?.configured.contains(option.key) == true ? "••••••" : tr("未设置")).font(.caption)
                  } else if let choice = option.values?.first(where: { $0.value == value }) {
                    Text(settings.localized(choice.label)).font(.caption)
                  } else if let text = value?.fieldText, !text.isEmpty { Text(text).font(.caption) }
                }
              }
            }
          }
        }
      }
    }
  }

  private func login(_ form: SiteLoginForm, _ settings: SiteSettings) -> some View {
    Form {
      Text(tr("登录信息会发送给原站，登录会话会保存在本机。")).font(.caption)
      if let hint = form.hint, !hint.isEmpty { Text(settings.localized(hint)) }
      ForEach(form.fields ?? []) { field in
        let binding = Binding<String>(get: { values[field.key] ?? "" }, set: { values[field.key] = $0 })
        let name = settings.localized(field.label ?? field.key)
        if field.secret == true || ["cookies","session"].contains(form.type ?? "") {
          SecureField(name, text: binding)
        } else { TextField(name, text: binding) }
      }
      Button(settings.localized(form.title ?? "登录")) {
        guard form.accepts(values) else { return }
        let submitted = values
        values = [:]
        perform {
          let result = try await session.signIn(library, source: site.key, values: submitted)
          account = result; signingIn = false
          if result.loggedIn { changed?(); signedIn?() }
        }
      }.disabled(!form.accepts(values))
    }
  }

  private func editor(_ option: PluginOption, _ settings: SiteSettings) -> some View {
    Form {
      let title = settings.localized(option.label ?? option.key)
      if option.key == "siteEndpointOrder", let entries = option.endpoints {
        let saved = draft.split(separator: ",").map(String.init)
        let sorted = entries.sorted { (saved.firstIndex(of: $0.key) ?? Int.max) < (saved.firstIndex(of: $1.key) ?? Int.max) }
        Section(header: Text(tr("访问域名"))) {
          ForEach(sorted.indices, id: \.self) { index in
            let entry = sorted[index]
            HStack(spacing: 12) {
              Text(String(index + 1)).monospacedDigit().foregroundStyle(.secondary)
              Text(URL(string: entry.origin)?.host ?? entry.origin).lineLimit(nil)
              Spacer()
              ForEach([-1, 1], id: \.self) { offset in
                Button {
                  var next = sorted.map(\.key)
                  next.swapAt(index, index + offset)
                  draft = next.joined(separator: ",")
                } label: {
                  Image(systemName: offset < 0 ? "chevron.up" : "chevron.down")
                    .frame(minWidth: 36, minHeight: 40)
                }
                .buttonStyle(.borderless)
                .accessibilityLabel(tr(offset < 0 ? "上移" : "下移"))
                .disabled(!sorted.indices.contains(index + offset))
              }
            }
          }
        }
        Section {
          Button(tr("保存")) { save(option, .text(draft)) }
          Button(tr("恢复默认")) { save(option, .text("")) }
        }
      } else if option.type == "select" {
        Section(header: Text(title)) {
          ForEach(option.values ?? [], id: \.value) { choice in
            Button(settings.localized(choice.label)) { save(option, choice.value) }
          }
        }
      } else {
        if option.key == "siteRequestHeaders" {
          Text(tr("Cookie 请使用「导入本站 Cookie」，User-Agent 请使用「自定义 User-Agent」。")).font(.caption)
        }
        if option.isPrivate { SecureField(title, text: $draft) }
        else { TextField(title, text: $draft) }
        Button(tr("保存")) {
          if option.type == "number" {
            guard let n = Decimal(string: draft, locale: Locale(identifier: "en_US_POSIX")) else { error = "保存失败，请重试"; return }
            save(option, .number(n))
          } else { save(option, .text(draft)) }
        }
      }
    }
  }

  private func save(_ option: PluginOption, _ value: PluginOptionValue) {
    if option.key == "siteCookieImport" { importedCookies = false }
    perform(inPlace: option.type == "switch") {
      do {
        state = try await session.changeSiteOption(library, source: site.key, key: option.key, value: value, management: management)
      } catch SourceFailure.Configuration where option.key == "siteCookieImport" {
        error = "Cookie 格式无效，请检查名称、值和长度。"
        return
      } catch SourceFailure.Storage {
        error = "保存失败，请重试"
        return
      }
      if option.key == "siteCookieImport" { importedCookies = true }
      editing = nil; draft = ""; changed?()
    }
  }

  private func perform(inPlace: Bool = false, _ action: @escaping @MainActor () async throws -> Void) {
    guard operation == nil else { return }
    error = nil
    savingSwitch = inPlace
    operation = Task {
      defer { operation = nil; savingSwitch = false }
      do { try await action() }
      catch { if !Task.isCancelled { self.error = siteMessage(error) } }
    }
  }
}

private extension PluginOption {
  var isPrivate: Bool { secret == true || type == "password" }
}
private extension PluginOptionValue {
  var fieldText: String? {
    switch self {
    case .text(let v): return v
    case .number(let v): return NSDecimalNumber(decimal: v).stringValue
    case .flag, .list, .none: return nil
    }
  }
}

@MainActor struct SiteDiagnosticButton: View {
  let session: ProgressSession
  let library: SourceLibrary
  let keys: [String]
  let tr: (String) -> String
  let names: [String: String]
  var review: ((String) -> Void)? = nil
  var compact = false
  @State private var order: String?
  private static let labels = [
    "feed": "首页", "ranking": "排行榜", "search": "搜索",
    "filters": "筛选", "page2": "第二页", "detail": "详情",
    "cover": "封面", "comments": "评论", "comic": "漫画",
    "novel": "小说", "article": "图文", "media": "媒体",
    "game": "游戏", "offers": "游戏资源", "card": "角色卡",
    "magnets": "磁链", "subscription": "订阅", "reverse": "图片反搜",
    "speed": "响应测速", "entry": "当前首选域名", "OK": "检查通过",
    "SKIPPED": "未执行", "RESOLVED": "仅解析地址", "UPLOAD_REQUIRED": "需要手动上传",
    "account": "站点账号",
    "NO_CREDENTIALS": "未配置登录凭证，已跳过检查",
    "INVALID_CREDENTIALS": "登录凭证无效或已过期，请重新登录",
    "AUTH_UNVERIFIED": "无法确认登录状态，请先登录后重试",
    "LOGIN_REQUIRED": "需要登录",
    "NO_SAMPLE": "无可用样本", "ERROR": "连通性检查失败", "CONFIG": "站点配置无效",
  ]
  private func localized(_ key: String) -> String {
    Self.labels[key].map(tr) ?? key
  }
  @State private var open = false
  @State private var reports = [ProgressSession.SiteDiagnostic]()
  @State private var expanded = Set<String>()
  @State private var total = 0
  @State private var task: Task<Void, Never>?
  @State private var report = ""
  @State private var failed = [String]()
  @State private var runID = UUID()

  private func cancel() {
    runID = UUID()
    task?.cancel()
    task = nil
  }

  private func start(_ targets: [String]) {
    let token = UUID()
    runID = token
    report = ""
    failed = []
    order = nil
    reports = []
    total = targets.count
    expanded = []
    task = Task {
      do {
        let value = try await session.diagnoseSites(library, keys: targets, all: true, speed: true,
                                                    pages: true, full: true, checks: nil)
        if token == runID {
          reports = value
          failed = value.filter(\.failed).map(\.source)
          if keys.count == 1 { order = value.first?.order }
          if value.count == 1, let first = value.first { expanded.insert(first.source) }
          report = value.isEmpty ? tr("未检测") : tr("已完成") + " · \(value.count)"
        }
      } catch {
        if token == runID { report = tr("加载失败") }
      }
      if token == runID { task = nil }
    }
  }

  @ViewBuilder private func result(_ site: ProgressSession.SiteDiagnostic) -> some View {
    let steps = site.routes.flatMap(\.steps)
    let auth = steps.first { $0.name == "account" || $0.code == "INVALID_CREDENTIALS" }
    let failure = steps.contains { $0.code == "OK" } ? "部分可用" : "连通性检查失败"
    let note = auth.map { localized($0.code) } ?? tr(site.failed || steps.isEmpty ? failure : "检查通过")
    let heading = VStack(alignment: .leading, spacing: 5) {
      Text(names[site.source] ?? site.source).font(.headline)
      Text(note).font(.subheadline).foregroundStyle(.secondary)
    }
    if steps.allSatisfy({ $0.name == "account" }) {
      heading
    } else {
      DisclosureGroup(isExpanded: Binding(get: { expanded.contains(site.source) }, set: { show in
        if show { expanded.insert(site.source) } else { expanded.remove(site.source) }
      })) {
        ForEach(site.routes.indices, id: \.self) { i in
          let route = site.routes[i]
          Text(route.origin.flatMap { URL(string: $0)?.host } ?? route.key ?? site.source).font(.headline)
          ForEach(route.steps.indices, id: \.self) { j in
            let step = route.steps[j]
            HStack {
              Text(localized(step.name))
              Spacer()
              Text(localized(step.code)).foregroundStyle(.secondary)
              if let ms = step.ms { Text("\(ms) ms").monospacedDigit() }
            }.font(.callout)
          }
        }
      } label: { heading }
    }
  }

  var body: some View {
    Button { open = true; start(keys) } label: {
      let title = tr("站点诊断") + " (\(keys.count))"
      Label(compact ? String(keys.count) : title, systemImage: "waveform.path.ecg")
        .accessibilityLabel(Text(title))
    }
    .help(tr("站点诊断"))
    .disabled(keys.isEmpty)
    .parkSheet(isPresented: $open) {
      VStack {
        ParkSubpageHeader(title: tr("站点诊断"), backLabel: tr("返回"), back: { cancel(); open = false })
        Form {
          Section {
            if task != nil {
              HStack {
                ProgressView().controlSize(.small)
                Text(tr("正在检查") + " · \(total)")
                Spacer()
                Button(tr("取消")) { cancel(); report = tr("已取消") }
              }
            } else {
              if !report.isEmpty { Text(report).font(.headline) }
              if !failed.isEmpty { Button(tr("复查失败站点")) { start(failed) } }
              if failed.count != keys.count { Button(tr("重新检查")) { start(keys) } }
            }
          } header: {
            Text(tr("检查所有域名的响应时间和页面连通性"))
          } footer: {
            Text(tr("仅解析地址不代表已播放。检查不会自动上传图片。"))
          }
          if !reports.isEmpty {
            Section {
              ForEach(reports, id: \.source) { site in result(site) }
              if let review, let order {
                Button(tr("按结果排序")) { open = false; review(order) }
              }
            }
          }
        }
      }
      .onDisappear { cancel() }
      #if os(macOS)
      .frame(minWidth: 470, minHeight: 430)
      #endif
    }
  }
}
