import AppKit

final class AppDelegate: NSObject, NSApplicationDelegate {
    private(set) var player: Player!
    var staysBehind = false // for tests, so that they do not get in anyone's way

    func applicationWillFinishLaunching(_ note: Notification) {
        try? FileManager.default.removeItem(at: Converter.cache) // leftovers from a crash
        player = Player()
        NSApp.mainMenu = makeMenu()
    }
    func applicationDidFinishLaunching(_ note: Notification) {
        RecognizedSubtitles.warmUp()
        if staysBehind { return player.window.orderBack(nil) }
        player.window.makeKeyAndOrderFront(nil)
        player.window.orderFrontRegardless()
        NSApp.activate(ignoringOtherApps: true) // plain activate() can leave the window behind Finder
    }
    func application(_ app: NSApplication, open urls: [URL]) { urls.first.map { player.open($0) } }
    func applicationShouldTerminateAfterLastWindowClosed(_ app: NSApplication) -> Bool { true }
    func applicationWillTerminate(_ note: Notification) {
        player.close()
        try? FileManager.default.removeItem(at: Converter.cache)
    }

    private func makeMenu() -> NSMenu {
        let bar = NSMenu()
        func add(_ title: String, _ items: [NSMenuItem]) {
            let item = NSMenuItem(), menu = NSMenu(title: title)
            items.forEach(menu.addItem)
            item.submenu = menu
            bar.addItem(item)
        }
        add("Dumb Movie Player 9000", [
            NSMenuItem(title: "About Dumb Movie Player 9000", action: #selector(NSApplication.orderFrontStandardAboutPanel(_:)), keyEquivalent: ""),
            NSMenuItem(title: "Hide", action: #selector(NSApplication.hide), keyEquivalent: "h"),
            NSMenuItem(title: "Quit Dumb Movie Player 9000", action: #selector(NSApplication.terminate), keyEquivalent: "q")])
        let open = NSMenuItem(title: "Open…", action: #selector(Player.chooseFile), keyEquivalent: "o")
        open.target = player
        add("File", [open, NSMenuItem(title: "Close", action: #selector(NSWindow.performClose), keyEquivalent: "w")])
        let full = NSMenuItem(title: "Fullscreen", action: #selector(NSWindow.toggleFullScreen), keyEquivalent: "f")
        full.keyEquivalentModifierMask = [.command, .control]
        let giant = NSMenuItem(title: "Giant Text", action: #selector(Player.toggleGiant), keyEquivalent: "g")
        giant.target = player
        add("View", [giant, full])
        return bar
    }
}
