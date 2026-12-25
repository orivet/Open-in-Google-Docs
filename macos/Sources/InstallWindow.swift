import SwiftUI

/// Shown when the app is started from the disk image or Downloads.
struct InstallView: View {
    static let size = CGSize(width: 440, height: 460)
    private enum Step: Equatable { case ready, working, failed(String) }

    @State private var step = Step.ready
    private let update = Installer.installedCopy != nil

    var body: some View {
        VStack(spacing: 0) {
            Icon(name: "mark", size: 72).padding(.top, 92).padding(.bottom, 26)
            Text(title).style(24, .bold, .bright).padding(.bottom, 10)
            Text(text).style(14.5, .medium, failed ? .bad : .subtle).multilineTextAlignment(.center).lineSpacing(4).frame(width: 344)
            Spacer()
            if step == .working { Bar(value: nil).padding(.bottom, 20) } else { MainButton(title: button, action: install) }
        }
        .padding(.horizontal, 32)
        .padding(.bottom, 40)
        .frame(width: Self.size.width, height: Self.size.height)
        .background(Color.background)
        .ignoresSafeArea()
    }

    private var failed: Bool { if case .failed = step { return true } else { return false } }

    private var title: String {
        switch step {
        case .ready: return App.name
        case .working: return update ? "Updating" : "Installing"
        case .failed: return "Something went wrong"
        }
    }

    private var text: String {
        switch step {
        case .ready: return "Open Word, Excel and PowerPoint files straight in Google Docs"
        case .working: return "Copying the app to Applications"
        case .failed(let reason): return reason
        }
    }

    private var button: String { failed ? "Try again" : update ? "Update" : "Install" }

    private func install() {
        step = .working
        Task {
            do {
                let app = try await Task.detached { try await Installer.install() }.value
                try await Task.sleep(nanoseconds: 700_000_000) // long enough to see what happened
                Installer.relaunch(app)
            } catch {
                step = .failed(explain(error) ?? "")
            }
        }
    }
}
