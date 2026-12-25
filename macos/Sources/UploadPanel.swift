import SwiftUI

/// Files on their way to Google Docs, one at a time. The small panel in the corner shows it.
@MainActor
final class UploadQueue: ObservableObject {
    struct Failure: Identifiable { let id = UUID(); let file: URL; let reason: String }

    static let shared = UploadQueue()

    @Published private(set) var current: URL?
    @Published private(set) var progress = Progress()
    @Published private(set) var failures: [Failure] = []
    @Published private(set) var started = 0
    @Published private(set) var total = 0
    @Published private(set) var speed = 0.0

    var onChange: () -> Void = {} // the app shows, resizes or closes the panel
    var isEmpty: Bool { current == nil && failures.isEmpty }

    private var queue: [URL] = []
    private var work: Task<Void, Never>?
    private var measured = (time: Date(), sent: Int64(0))

    func add(_ files: [URL]) {
        if isEmpty { started = 0; total = 0 }
        queue += files
        total += files.count
        if current == nil { next() }
    }

    private func next() {
        guard !queue.isEmpty else {
            current = nil
            onChange()
            return
        }
        let file = queue.removeFirst()
        current = file
        started += 1
        progress = Progress()
        speed = 0
        measured = (Date(), 0)
        onChange()
        work = Task {
            do {
                let google = Google { progress in Task { @MainActor in self.show(progress, for: file) } }
                App.open(try await google.upload(file))
            } catch {
                guard !Task.isCancelled else { return }
                if let reason = explain(error) { failures.append(Failure(file: file, reason: reason)) }
            }
            guard !Task.isCancelled else { return }
            next()
        }
    }

    private func show(_ progress: Progress, for file: URL) {
        guard file == current else { return }
        self.progress = progress
        let time = Date().timeIntervalSince(measured.time)
        guard progress.stage == .uploading, time > 0.4 else { return }
        let now = Double(progress.sent - measured.sent) / time
        speed = speed == 0 ? now : speed * 0.6 + now * 0.4
        measured = (Date(), progress.sent)
    }

    func skip() {
        work?.cancel()
        next()
    }

    func retry() {
        let files = failures.map(\.file)
        failures = []
        add(files)
    }

    func dismiss() {
        failures = []
        onChange()
    }
}

struct UploadView: View {
    @ObservedObject var queue: UploadQueue

    var body: some View {
        Group {
            if let file = queue.current { working(file) } else if !queue.failures.isEmpty { failed } else { done }
        }
        .padding(20)
        .frame(width: 400)
        .background(Color.background)
        .clipShape(RoundedRectangle(cornerRadius: 14, style: .continuous))
        .overlay(RoundedRectangle(cornerRadius: 14, style: .continuous).strokeBorder(Color.muted))
    }

    private func working(_ file: URL) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 12) {
                Icon(name: FileKind.of(file.lastPathComponent)?.icon ?? "doc", size: 32)
                VStack(alignment: .leading, spacing: 2) {
                    Text(file.lastPathComponent).style(14.5, .semibold, .bright)
                    Text(title).style(13, .medium, .subtle)
                }
                .lineLimit(1)
                Spacer(minLength: 0)
                close { queue.skip() }
            }
            .padding(.bottom, 6)
            Bar(value: queue.progress.stage == .uploading ? part : nil)
            HStack {
                Text(detail).style(12.5, .medium, .faint)
                Spacer()
                if queue.progress.stage == .uploading { Text("\(Int((part * 100).rounded()))%").style(12.5, .semibold, .soft).monospacedDigit() }
            }
        }
    }

    private var part: Double { queue.progress.total > 0 ? Double(queue.progress.sent) / Double(queue.progress.total) : 0 }

    private var title: String {
        let many = queue.total > 1 ? "\(queue.started) of \(queue.total) · " : ""
        switch queue.progress.stage {
        case .waitingForBrowser: return "Sign in to Google in your browser"
        case .uploading: return many + "Uploading to Drive"
        case .converting: return many + "Google is converting"
        case .connecting: return many + "Connecting"
        }
    }

    private var detail: String {
        let progress = queue.progress
        switch progress.stage {
        case .waitingForBrowser: return "The upload continues once you're signed in"
        case .converting: return size(progress.total) + " uploaded"
        case .connecting: return " "
        case .uploading:
            var text = size(progress.sent) + " of " + size(progress.total)
            guard queue.speed > 0 else { return text }
            text += " · " + size(Int64(queue.speed)) + "/s"
            let left = Double(progress.total - progress.sent) / queue.speed
            return left > 3 ? text + " · " + (left < 60 ? "\(Int(left)) s left" : "\(Int((left / 60).rounded(.up))) min left") : text
        }
    }

    private func size(_ bytes: Int64) -> String {
        bytes < 1 << 20 ? "\(max(1, bytes >> 10)) KB" : String(format: bytes < 100 << 20 ? "%.1f MB" : "%.0f MB", Double(bytes) / 1_048_576)
    }

    private var done: some View {
        HStack(spacing: 16) {
            Check()
            VStack(alignment: .leading, spacing: 3) {
                Text(queue.total > 1 ? "\(queue.total) files done" : "Done").style(15, .semibold, .bright)
                Text("Opening in your browser").style(13, .medium, .subtle)
            }
            Spacer()
        }
        .frame(height: 76)
    }

    private var failed: some View {
        VStack(alignment: .leading, spacing: 14) {
            HStack {
                Text(queue.total == 1 ? "Upload failed" : "\(queue.failures.count) of \(queue.total) uploads failed").style(15, .semibold, .bright)
                Spacer()
                close { queue.dismiss() }
            }
            ForEach(queue.failures.prefix(3)) { failure in
                HStack(spacing: 12) {
                    Icon(name: FileKind.of(failure.file.lastPathComponent)?.icon ?? "doc", size: 28)
                    VStack(alignment: .leading, spacing: 2) {
                        Text(failure.file.lastPathComponent).style(13.5, .semibold, .soft).lineLimit(1)
                        Text(failure.reason).style(12.5, .medium, .bad).lineLimit(2).fixedSize(horizontal: false, vertical: true)
                    }
                }
            }
            if queue.failures.count > 3 { Text("and \(queue.failures.count - 3) more").style(12.5, .medium, .faint).padding(.leading, 40) }
            HStack(spacing: 8) {
                TextButton("Try again", .primary, size: 14) { queue.retry() }
                TextButton("Close", .secondary, size: 14) { queue.dismiss() }
            }
            .frame(height: 40)
        }
    }

    private func close(_ action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: "xmark").font(.system(size: 11, weight: .semibold)).frame(width: 24, height: 24).contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .foregroundColor(.subtle)
        .accessibilityLabel("Dismiss")
    }
}
