import SwiftUI
import ParkCore

private struct AutomaticContentTranslation: EnvironmentKey { static let defaultValue = false }
extension EnvironmentValues {
    var autoTranslateContent: Bool {
        get { self[AutomaticContentTranslation.self] }
        set { self[AutomaticContentTranslation.self] = newValue }
    }
}

@MainActor final class TranslationPage: ObservableObject {
    @Published var override: Bool?
    @Published private(set) var revision = 0
    @Published private(set) var failed = false
    func retry() { failed = false; revision += 1 }
    func reportFailure() { failed = true }
    func toggle(automatic: Bool) {
        failed = false
        override = !(override ?? automatic)
    }
}

@MainActor struct TranslationControls: View {
    @ObservedObject var page: TranslationPage
    let tr: (String) -> String
    @Environment(\.autoTranslateContent) private var automatic
    var body: some View {
        let translated = page.override ?? automatic
        if page.failed {
            Menu {
                Button(tr(translated ? "显示原文（仅当前页面）" : "翻译当前页面")) { page.toggle(automatic: automatic) }
                Button(tr("翻译失败，请重试")) { page.retry() }
            } label: {
                Image(systemName: translated ? "character.bubble.fill" : "character.bubble")
            }
            .buttonStyle(ParkCircleGlassButtonStyle())
            .accessibilityLabel(Text(tr("内容翻译")))
        } else {
            Button { page.toggle(automatic: automatic) } label: {
                Image(systemName: translated ? "character.bubble.fill" : "character.bubble")
            }
            .buttonStyle(ParkCircleGlassButtonStyle())
            .accessibilityLabel(Text(tr(translated ? "显示原文（仅当前页面）" : "翻译当前页面")))
        }
    }
}

@MainActor final class TagLabels: ObservableObject {
    @Published private(set) var key: TagPackKey?
    private var dictionary: SearchDictionary?
    func load(_ target: TagPackKey, session: ProgressSession) async {
        key = nil
        dictionary = nil
        do {
            let pack = try await session.tagDictionary(source: target.source, locale: target.locale)
            try Task.checkCancellation()
            dictionary = pack
            key = target
        } catch { /* Keep the original until the installed pack can be checked. */ }
    }
    func lookup(_ name: String, namespace: String) -> String? {
        dictionary?.translation(name: name, namespace: namespace)
    }
    func choice(_ name: String, key: String) -> String? {
        guard ["tag", "tags", "genre", "category", "categories"].contains(key) else { return nil }
        return lookup(name, namespace: key)
    }
}

@MainActor private struct LoadTagLabels: ViewModifier {
    let labels: TagLabels
    let session: ProgressSession
    let target: TagPackKey
    @State private var revision = 0
    func body(content: Content) -> some View {
        content.task(id: "\(target.source)/\(target.locale)/\(revision)") {
            await labels.load(target, session: session)
        }.onReceive(NotificationCenter.default.publisher(for: .tagPackChanged)) { notification in
            if notification.object as? TagPackKey == target { revision += 1 }
        }
    }
}

extension View {
    @MainActor func loadTagLabels(_ labels: TagLabels, session: ProgressSession, source: String, locale: String) -> some View {
        modifier(LoadTagLabels(labels: labels, session: session, target: TagPackKey(source: source, locale: locale)))
    }
}

@MainActor struct LibraryTitle: View {
    let work: LibraryWork
    let session: ProgressSession
    let locale: String
    var bookTitle = false
    @StateObject private var page = TranslationPage()
    var body: some View {
        if !["local", "tavern-session"].contains(work.source), work.media != "bundle",
           let library = InstalledSources.library {
            RemoteText(original: work.title, dictionary: nil, session: session, library: library,
                       locale: locale, page: page, bookTitle: bookTitle)
        } else { Text(bookTitle ? bookTitleLines(work.title) : work.title) }
    }
}

// Measure the exact translated string with the system font and Dynamic Type.
// The hidden copies always use the collapsed limits, even while the reader is expanded.
private struct TitleHeights: PreferenceKey {
    static let defaultValue: [Int: CGFloat] = [:]
    static func reduce(value: inout [Int: CGFloat], nextValue: () -> [Int: CGFloat]) {
        value.merge(nextValue(), uniquingKeysWith: { _, new in new })
    }
}

struct DetailTitleStyle {
    let primary: Bool
    let expanded: Bool
    let clipped: Binding<Bool>
}

private struct MeasuredTitle: View {
    let text: String
    let style: DetailTitleStyle
    @State private var compact = false
    @State private var long = false
    @ScaledMetric(relativeTo: .body) private var compactSize: CGFloat = 18

    private var normal: Font { Font.system(compact ? .title2 : .title, design: .serif).weight(.semibold) }
    private var font: Font {
        if !style.primary { return .subheadline }
        if !long { return normal }
        return (compact ? Font.system(size: compactSize, design: .serif) : .system(.title2, design: .serif)).weight(.semibold)
    }

    private func sample(_ font: Font, lines: Int?, key: Int) -> some View {
        Text(verbatim: text).font(font).lineLimit(lines)
            .fixedSize(horizontal: false, vertical: true)
            .background(GeometryReader { g in
                Color.clear.preference(key: TitleHeights.self, value: [key: g.size.height])
            })
    }

    var body: some View {
        let limit = style.primary ? 4 : 2
        Text(verbatim: text).font(font).lineLimit(style.expanded ? nil : limit)
            .fixedSize(horizontal: false, vertical: true)
            .frame(maxWidth: .infinity, alignment: .leading)
            .background(GeometryReader { geometry in
                ZStack(alignment: .topLeading) {
                    if style.primary {
                        sample(normal, lines: nil, key: 0)
                        sample(normal, lines: 2, key: 1)
                    }
                    sample(font, lines: nil, key: 2)
                    sample(font, lines: limit, key: 3)
                }
                .frame(width: geometry.size.width, alignment: .leading)
                .hidden().accessibilityHidden(true)
                .onAppear { compact = geometry.size.width < 480 }
                .onChange(of: geometry.size.width) { compact = $0 < 480 }
            })
            .onPreferenceChange(TitleHeights.self) { heights in
                if let full = heights[0], let two = heights[1] { long = full > two + 0.5 }
                if let full = heights[2], let folded = heights[3] {
                    style.clipped.wrappedValue = full > folded + 0.5
                }
            }
    }
}

@MainActor struct RemoteText: View {
    let original: String
    let dictionary: String?
    let session: ProgressSession
    let library: SourceLibrary
    let locale: String
    @ObservedObject var page: TranslationPage
    var bookTitle = false
    var detailStyle: DetailTitleStyle? = nil
    @Environment(\.autoTranslateContent) private var automatic
    @Environment(\.privacyObscured) private var obscured
    @State private var result: String?
    @State private var received: TranslationKey?
    private struct TranslationKey: Hashable {
        let source, locale: String
    }
    private struct TranslationRequest: Hashable {
        let key: TranslationKey
        let active: Bool
        let revision: Int
    }
    private var request: TranslationRequest {
        TranslationRequest(key: TranslationKey(source: original, locale: locale),
                           active: (page.override ?? automatic) && !obscured && dictionary == nil, revision: page.revision)
    }
    var body: some View {
        let showing = page.override == false ? original : dictionary ?? (request.active && received == request.key ? result : nil) ?? original
        let displayed = bookTitle ? bookTitleLines(showing) : showing
        Group {
            if let detailStyle {
                MeasuredTitle(text: displayed, style: detailStyle)
            } else {
                Text(verbatim: displayed)
            }
        }.task(id: request) {
            let target = request
            guard target.active, received != target.key else { return }
            do {
                let translated = try await session.translateVisibleText(target.key.source, locale: target.key.locale, library: library)
                try Task.checkCancellation()
                result = translated; received = target.key
            } catch { if !Task.isCancelled { page.reportFailure() } }
        }
    }
}
