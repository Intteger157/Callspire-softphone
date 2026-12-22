import SwiftUI
import AppKit

/// Dialer — phone-style layout: line status, large number display, keypad, call button.
struct DialerView: View {
    @EnvironmentObject var state: AppState
    @FocusState private var numberFocused: Bool
    var compact = false

    private var toneMode: Bool { state.call?.state.usesToneKeypad == true }
    private var idle: Bool { state.call == nil && state.connectionPicker == nil }

    private let keys: [(String, String?)] = [
        ("1", nil), ("2", "ABC"), ("3", "DEF"),
        ("4", "GHI"), ("5", "JKL"), ("6", "MNO"),
        ("7", "PQRS"), ("8", "TUV"), ("9", "WXYZ"),
        ("*", nil), ("0", "+"), ("#", nil),
    ]

    var body: some View {
        VStack(spacing: compact ? 16 : 0) {
            statusArea
                .padding(.top, compact ? 0 : 16)
                .padding(.horizontal, 24)

            if !compact { Spacer(minLength: 16) }

            VStack(spacing: compact ? 16 : 22) {
                if toneMode {
                    VStack(spacing: 6) {
                        Text("Keypad").font(.system(size: 26, weight: .light))
                        Text(state.call?.state.isOnHold == true ? "Call on hold" : "Send tones to the active call")
                            .font(.callout)
                            .foregroundStyle(.secondary)
                    }
                } else {
                    numberDisplay
                }
                keypad
                if state.call == nil || (!compact && !toneMode && state.call?.state.showIncomingButtons == false) {
                    callActions
                }
            }

            if !compact { Spacer(minLength: 24) }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .onAppear { numberFocused = idle }
        .onChange(of: idle) { numberFocused = $0 }
        .onChange(of: toneMode) { if $0 { numberFocused = false } }
    }

    // MARK: - Status

    @ViewBuilder
    private var statusArea: some View {
        let main = state.main.main
        VStack(spacing: 8) {
            if !main.isConfigured && !main.isOnline {
                setupBanner
            } else {
                lineRow(main, slot: "main")
                if state.main.secondary.isConfigured {
                    lineRow(state.main.secondary, slot: "secondary")
                }
            }
            if state.main.amoCrmConfigured {
                HStack(spacing: 6) {
                    StatusDot(tone: state.main.amoCrmOnline ? .online : .warning)
                    Text("Kommo")
                        .font(.caption).callspireFontWeight(.medium)
                    Text(state.main.amoCrmStatusText)
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
            }
            if let banner = state.main.sipAuthFailureText, !banner.isEmpty {
                Label(banner, systemImage: "exclamationmark.triangle.fill")
                    .font(.callout)
                    .foregroundStyle(.red)
            }
        }
        .frame(maxWidth: .infinity)
    }

    private var setupBanner: some View {
        HStack(spacing: 12) {
            Image(systemName: "phone.badge.plus")
                .font(.title2)
                .symbolRenderingMode(.hierarchical)
                .foregroundStyle(.secondary)
            VStack(alignment: .leading, spacing: 2) {
                Text("No line configured").font(.callout).callspireFontWeight(.semibold)
                Text("Add your SIP or WebRTC account to start calling.")
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
            Spacer(minLength: 12)
            Button("Set Up…") { state.openSettings(panel: .connection) }
                .buttonStyle(.borderedProminent)
                .controlSize(.small)
        }
        .padding(12)
        .frame(maxWidth: 440)
        .background(MacTheme.controlFill, in: RoundedRectangle(cornerRadius: 12))
    }

    private func lineRow(_ c: ConnectionStatus, slot: String) -> some View {
        HStack(spacing: 6) {
            StatusDot(tone: c.isError ? .error : (c.isOnline ? .online : .offline))
            Text(c.label.isEmpty ? (slot == "main" ? "Main line" : "Second line") : c.label)
                .font(.caption).callspireFontWeight(.medium)
            Text(c.text.isEmpty ? (c.isOnline ? "Connected" : "Not connected") : c.text)
                .font(.caption)
                .foregroundStyle(.secondary)
                .lineLimit(1)
            if !c.isOnline {
                Button("Reconnect") { state.reconnect(slot: slot) }
                    .buttonStyle(.link)
                    .font(.caption)
            }
        }
    }

    // MARK: - Number

    private var numberDisplay: some View {
        let width: CGFloat = compact ? 292 : 320
        return VStack(spacing: 12) {
            NumberField(
                text: Binding(get: { state.main.phoneNumber }, set: { state.setPhone($0) }),
                focused: $numberFocused,
                width: width,
                onSubmit: { if canDial { state.placeCall() } }
            )

            if state.main.showCallerIdPicker && !state.main.callerIds.isEmpty {
                CallerIdPicker(
                    items: state.main.callerIds,
                    selected: state.main.selectedCallerId ?? state.main.callerIds.first?.number,
                    onSelect: { state.selectCallerId($0) }
                )
                .frame(maxWidth: width)
                .disabled(state.call != nil)
            }
        }
    }

    // MARK: - Keypad / Call

    private var keypad: some View {
        let rows = stride(from: 0, to: keys.count, by: 3).map { Array(keys[$0..<min($0 + 3, keys.count)]) }
        return VStack(spacing: compact ? 10 : 14) {
            ForEach(Array(rows.enumerated()), id: \.offset) { _, row in
                HStack(spacing: compact ? 16 : 22) {
                    ForEach(row, id: \.0) { key in
                        let size: CGFloat = compact ? 54 : MacTheme.keypadKey
                        if toneMode {
                            KeypadKey(label: key.0, letters: key.1, size: size) {
                                guard state.call?.state.canSendTones == true else { return }
                                state.callVerb("sendDtmf", digit: key.0)
                            }
                            .keyboardShortcut(KeyEquivalent(Character(key.0)), modifiers: [])
                            .disabled(state.call?.state.canSendTones != true)
                            .opacity(state.call?.state.isOnHold == true ? 0.45 : 1)
                        } else {
                            KeypadKey(label: key.0, letters: key.1, size: size) {
                                state.setPhone(state.main.phoneNumber + key.0)
                                numberFocused = true
                            }
                        }
                    }
                }
            }
        }
    }

    private var callActions: some View {
        HStack(spacing: 16) {
            if state.main.showSplitCallButtons {
                CallActionButton(title: state.main.splitPrimaryLabel, enabled: canDial) {
                    state.placeCall(slot: "main")
                }
                .keyboardShortcut(.defaultAction)
                CallActionButton(title: state.main.splitSecondaryLabel, enabled: canDial) {
                    state.placeCall(slot: "secondary")
                }
                .keyboardShortcut(.return, modifiers: .shift)
            } else {
                CallActionButton(enabled: canDial) { state.placeCall() }
                    .keyboardShortcut(.defaultAction)
                    .help(state.main.canCall ? "Call" : "No connection")
            }
        }
    }

    private var canDial: Bool {
        idle && state.main.canDialFromKeypad && !state.main.phoneNumber.trimmingCharacters(in: .whitespaces).isEmpty
    }
}

// MARK: - Number field

/// Rounded input with the backspace button inside. Backspace keeps its slot when hidden so the
/// centred number does not shift; a long press clears the whole number.
private struct NumberField: View {
    @Binding var text: String
    var focused: FocusState<Bool>.Binding
    let width: CGFloat
    var onSubmit: () -> Void

    @State private var hover = false

    private var isFocused: Bool { focused.wrappedValue }
    private var digitSize: CGFloat {
        let preferred: CGFloat = width < 300 ? 25 : 28
        let fitting = (width - 100) / (CGFloat(max(text.count, 1)) * 0.62)
        return max(16, min(preferred, fitting))
    }

    var body: some View {
        HStack(spacing: 0) {
            Color.clear.frame(width: 40, height: 1)

            Group {
                if #available(macOS 13.0, *) {
                    TextField("", text: $text, prompt: Text("Enter number").foregroundColor(Color.secondary.opacity(0.55)))
                } else {
                    TextField("Enter number", text: $text)
                }
            }
            .textFieldStyle(.plain)
            .font(.system(size: digitSize, weight: .regular, design: .monospaced))
            .multilineTextAlignment(.center)
            .lineLimit(1)
            .focused(focused)
            .callspireSuppressSystemFocusRing()
            .onSubmit(onSubmit)
            .frame(maxWidth: .infinity)
            .contentShape(Rectangle())
            .onTapGesture { focused.wrappedValue = true }

            BackspaceButton(
                onTap: {
                    guard !text.isEmpty else { return }
                    text.removeLast()
                    focused.wrappedValue = true
                },
                onClear: {
                    text = ""
                    focused.wrappedValue = true
                }
            )
            .opacity(text.isEmpty ? 0 : 1)
            .allowsHitTesting(!text.isEmpty)
            .frame(width: 40)
            .zIndex(1)
        }
        .padding(.horizontal, 6)
        .frame(width: width, height: 56)
        .background(
            RoundedRectangle(cornerRadius: 14)
                .fill(MacTheme.controlFill)
        )
        .overlay(
            RoundedRectangle(cornerRadius: 14)
                .fill(Color.primary.opacity(hover || isFocused ? 0.05 : 0))
                .allowsHitTesting(false)
        )
        .overlay(
            RoundedRectangle(cornerRadius: 14)
                .strokeBorder(isFocused ? Color.accentColor.opacity(0.38) : MacTheme.separator.opacity(0.55),
                              lineWidth: 1)
                .allowsHitTesting(false)
        )
        .onHover { hover = $0 }
        .animation(.easeOut(duration: 0.12), value: text.isEmpty)
        .animation(.easeOut(duration: 0.12), value: isFocused)
    }
}

/// AppKit button so clicks are not swallowed by the field’s focus tap or SwiftUI gesture stacking.
private struct BackspaceButton: NSViewRepresentable {
    var onTap: () -> Void
    var onClear: () -> Void

    func makeNSView(context: Context) -> NSButton {
        let button = BackspaceNSButton(onTap: onTap, onClear: onClear)
        button.toolTip = "Delete (hold to clear)"
        button.setContentHuggingPriority(.required, for: .horizontal)
        button.setContentHuggingPriority(.required, for: .vertical)
        return button
    }

    func updateNSView(_ nsView: NSButton, context: Context) {
        guard let button = nsView as? BackspaceNSButton else { return }
        button.onTap = onTap
        button.onClear = onClear
    }
}

private final class BackspaceNSButton: NSButton {
    var onTap: (() -> Void)?
    var onClear: (() -> Void)?
    private var holdTimer: Timer?
    private var didLongPress = false

    convenience init(onTap: @escaping () -> Void, onClear: @escaping () -> Void) {
        self.init(frame: NSRect(x: 0, y: 0, width: 32, height: 32))
        self.onTap = onTap
        self.onClear = onClear
        image = NSImage(systemSymbolName: "delete.backward.fill", accessibilityDescription: "Delete")
        isBordered = false
        bezelStyle = .inline
        imagePosition = .imageOnly
        imageScaling = .scaleProportionallyDown
        contentTintColor = NSColor.secondaryLabelColor
    }

    override var intrinsicContentSize: NSSize { NSSize(width: 32, height: 32) }

    override func mouseDown(with event: NSEvent) {
        didLongPress = false
        holdTimer?.invalidate()
        holdTimer = Timer.scheduledTimer(withTimeInterval: 0.5, repeats: false) { [weak self] _ in
            guard let self else { return }
            self.didLongPress = true
            self.onClear?()
        }
    }

    override func mouseUp(with event: NSEvent) {
        holdTimer?.invalidate()
        holdTimer = nil
        if !didLongPress { onTap?() }
        didLongPress = false
    }
}

// MARK: - Caller ID picker

private struct CallerIdPicker: View {
    let items: [CallerIdItem]
    let selected: String?
    var onSelect: (String) -> Void

    @State private var open = false
    @State private var hover = false

    private var current: CallerIdItem? {
        items.first(where: { $0.number == selected }) ?? items.first
    }

    var body: some View {
        Button { open.toggle() } label: {
            HStack(spacing: 8) {
                Image(systemName: "person.crop.circle.fill")
                    .symbolRenderingMode(.hierarchical)
                    .font(.system(size: 15))
                    .foregroundStyle(.secondary)
                Text("From")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                if let current {
                    Text(Self.title(current))
                        .font(.callout).callspireFontWeight(.medium)
                        .lineLimit(1)
                    if !current.number.isEmpty, !Self.title(current).contains(current.number) {
                        Text(current.number)
                            .font(.system(.callout, design: .monospaced))
                            .foregroundStyle(.secondary)
                            .lineLimit(1)
                    }
                } else {
                    Text("Caller ID").font(.callout).callspireFontWeight(.medium)
                }
                Image(systemName: "chevron.up.chevron.down")
                    .font(.system(size: 9, weight: .semibold))
                    .foregroundStyle(.secondary)
            }
            .padding(.leading, 8)
            .padding(.trailing, 12)
            .padding(.vertical, 6)
            .background(Capsule().fill(Color.primary.opacity(hover || open ? 0.1 : 0.06)))
            .overlay(Capsule().strokeBorder(MacTheme.separator.opacity(0.5), lineWidth: 1))
            .contentShape(Capsule())
        }
        .buttonStyle(.plain)
        .onHover { hover = $0 }
        .help("Outbound Caller ID")
        .popover(isPresented: $open, arrowEdge: .bottom) {
            list
        }
    }

    private var list: some View {
        VStack(alignment: .leading, spacing: 2) {
            Text("Outbound Caller ID")
                .font(.caption).callspireFontWeight(.semibold)
                .foregroundStyle(.secondary)
                .padding(.horizontal, 10)
                .padding(.top, 4)
                .padding(.bottom, 2)
            ScrollView {
                VStack(spacing: 2) {
                    ForEach(items) { item in
                        CallerIdRow(item: item, isSelected: item.number == current?.number) {
                            onSelect(item.number)
                            open = false
                        }
                    }
                }
            }
            .frame(maxHeight: 280)
        }
        .padding(6)
        .frame(width: 300)
    }

    static func title(_ item: CallerIdItem) -> String {
        if !item.name.isEmpty { return item.name }
        if !item.displayText.isEmpty { return item.displayText }
        return item.number
    }
}

private struct CallerIdRow: View {
    let item: CallerIdItem
    let isSelected: Bool
    var action: () -> Void
    @State private var hover = false

    var body: some View {
        Button(action: action) {
            HStack(spacing: 10) {
                Image(systemName: "checkmark")
                    .font(.system(size: 11, weight: .bold))
                    .foregroundStyle(.primary)
                    .opacity(isSelected ? 1 : 0)
                    .frame(width: 14)
                VStack(alignment: .leading, spacing: 1) {
                    Text(CallerIdPicker.title(item))
                        .font(.callout).callspireFontWeight(isSelected ? .semibold : .regular)
                        .lineLimit(1)
                    if !item.number.isEmpty, !CallerIdPicker.title(item).contains(item.number) {
                        Text(item.number)
                            .font(.system(.caption, design: .monospaced))
                            .foregroundStyle(.secondary)
                    }
                }
                Spacer(minLength: 0)
            }
            .padding(.horizontal, 8)
            .padding(.vertical, 6)
            .background(RoundedRectangle(cornerRadius: 6)
                .fill(hover ? MacTheme.selectionFill : Color.clear))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .onHover { hover = $0 }
    }
}
