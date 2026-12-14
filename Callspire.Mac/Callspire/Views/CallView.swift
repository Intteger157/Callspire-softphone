import SwiftUI

/// The right-hand call panel. Leaving the dialer does not end the session.
struct CallView: View {
    @EnvironmentObject var state: AppState
    let info: CallWindowInfo
    @State private var showAudioDevices = false
    @State private var kommo: ActiveCallKommoContext?

    private var call: CallState { info.state }
    private var title: String { info.phoneNumber.isEmpty ? call.callerDisplay : info.phoneNumber }
    private let keys = ["1", "2", "3", "4", "5", "6", "7", "8", "9", "*", "0", "#"]

    private var callerName: String? {
        let display = call.callerDisplay
        let suffix = " (\(info.phoneNumber))"
        let name = display.hasSuffix(suffix) ? String(display.dropLast(suffix.count)) : display
        return name.isEmpty || name == title ? nil : name
    }

    var body: some View {
        HStack(alignment: .center, spacing: 22) {
            if !call.showIncomingButtons {
                VStack(spacing: 12) {
                    LazyVGrid(columns: Array(repeating: GridItem(.fixed(38), spacing: 5), count: 3), spacing: 5) {
                        ForEach(keys, id: \.self) { digit in
                            Button { state.callVerb("sendDtmf", digit: digit) } label: {
                                Text(digit)
                                    .font(.system(size: 17, weight: .medium, design: .monospaced))
                                    .frame(width: 38, height: 38)
                                    .background(Color.primary.opacity(0.08), in: Circle())
                                    .contentShape(Circle())
                            }
                            .buttonStyle(PressScaleStyle())
                        }
                    }
                    .disabled(!call.showControls)
                    .opacity(call.showControls ? 1 : 0.45)

                    if call.showControls {
                        controls
                    }
                    if call.showHangupButton {
                        callButton("End call", symbol: "phone.down.fill", color: .red) { state.callVerb("hangup") }
                            .keyboardShortcut(.escape, modifiers: [])
                    }
                }
                .frame(width: 124)
            }

            GeometryReader { geometry in
                ScrollView {
                    VStack(alignment: call.showIncomingButtons ? .center : .leading, spacing: 12) {
                        callDetails
                        if call.showIncomingButtons {
                            HStack(spacing: 18) {
                                callButton("Decline", symbol: "phone.down.fill", color: .red) { state.callVerb("reject") }
                                callButton("Answer", symbol: "phone.fill", color: .green) { state.callVerb("answer") }
                                    .keyboardShortcut(.defaultAction)
                            }
                        }
                    }
                    .frame(maxWidth: .infinity, minHeight: geometry.size.height,
                           alignment: call.showIncomingButtons ? .center : .leading)
                }
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .task(id: state.main.amoCrmConfigured) {
            kommo = nil
            guard state.main.amoCrmConfigured else { return }
            let context = await state.loadActiveCallKommoContext(info.sessionId)
            if !Task.isCancelled { kommo = context }
        }
    }

    private var callDetails: some View {
        VStack(alignment: call.showIncomingButtons ? .center : .leading, spacing: 8) {
            Text(title)
                .font(.system(size: 24, weight: .semibold, design: .rounded))
                .lineLimit(1)
                .minimumScaleFactor(0.65)
                .callspireTextSelectionEnabled()

            if !state.main.amoCrmConfigured, let callerName {
                Text(callerName)
                    .font(.callout)
                    .foregroundStyle(.secondary)
            }

            HStack(spacing: 8) {
                if !call.statusText.isEmpty {
                    Text(call.statusText).font(.callout).callspireFontWeight(.medium).foregroundStyle(toneColor)
                }
                if !call.timerText.isEmpty {
                    Text(call.timerText)
                        .font(.system(.callout, design: .monospaced))
                        .foregroundStyle(.secondary)
                }
            }

            HStack(spacing: 6) {
                TransportBadge(label: info.transportLabel, isWebRtc: info.isWebRtc)
                if !info.connectionLabel.isEmpty {
                    Text(info.connectionLabel)
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                }
                if call.isRecordingIndicatorVisible {
                    Label("REC", systemImage: "record.circle.fill")
                        .font(.caption2).callspireFontWeight(.bold)
                        .foregroundStyle(.white)
                        .padding(.horizontal, 7).padding(.vertical, 2)
                        .background(Color.red, in: Capsule())
                }
            }
            if call.showLinkQuality {
                LinkQualityRow(
                    level: call.linkQualityLevel,
                    bars: call.linkQualityBars,
                    label: call.linkQualityLabel,
                    detail: call.linkQualityDetail
                )
            }
            let contactName = kommo?.contactName ?? callerName
            if state.main.amoCrmConfigured, contactName != nil || info.kommoLeadId != nil {
                Divider().padding(.vertical, 3)
                VStack(alignment: call.showIncomingButtons ? .center : .leading, spacing: 4) {
                    Text("Kommo").font(.caption).foregroundStyle(.secondary)
                    if let contactName {
                        Text(contactName)
                            .font(.callout).callspireFontWeight(.medium)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                    if let deal = info.kommoLeadId {
                        Text(kommo?.leadName ?? "Deal #\(deal)").font(.caption).foregroundStyle(.secondary)
                    }
                }
            }
        }
        .multilineTextAlignment(call.showIncomingButtons ? .center : .leading)
    }

    private var controls: some View {
        HStack(spacing: 5) {
            control(call.isMuted ? "Unmute" : "Mute", symbol: call.isMuted ? "mic.slash.fill" : "mic.fill",
                    active: call.isMuted) { state.callVerb("toggleMute") }
            control(call.isOnHold ? "Resume" : "Hold", symbol: call.isOnHold ? "play.fill" : "pause.fill",
                    active: call.isOnHold) { state.callVerb("toggleHold") }
            control("Audio devices", symbol: "speaker.wave.2.fill") { showAudioDevices = true }
                .popover(isPresented: $showAudioDevices, arrowEdge: .bottom) {
                    CallAudioDevicesSheet().environmentObject(state)
                }
        }
    }

    private func control(_ title: String, symbol: String, active: Bool = false, action: @escaping () -> Void) -> some View {
        RoundIconButton(symbol: symbol, size: 38, active: active, help: title, action: action)
            .accessibilityLabel(title)
    }

    private func callButton(_ title: String, symbol: String, color: Color, action: @escaping () -> Void) -> some View {
        RoundIconButton(symbol: symbol, size: 48, fill: color, foreground: .white, help: title, action: action)
            .accessibilityLabel(title)
    }

    private var toneColor: Color {
        switch call.statusTone.lowercased() {
        case "good", "success": return .green
        case "bad", "error": return .red
        case "warning": return .orange
        default: return .secondary
        }
    }
}


private struct LinkQualityRow: View {
    let level: String
    let bars: Int
    let label: String
    let detail: String

    private var color: Color {
        switch level {
        case "excellent", "good": return Color(red: 0.14, green: 0.65, blue: 0.35)
        case "fair": return Color(red: 0.90, green: 0.64, blue: 0.24)
        case "poor": return Color(red: 0.91, green: 0.36, blue: 0.30)
        default: return .secondary
        }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 2) {
            HStack(spacing: 8) {
                HStack(alignment: .bottom, spacing: 2) {
                    ForEach(0..<4, id: \.self) { index in
                        RoundedRectangle(cornerRadius: 1, style: .continuous)
                            .fill(index < bars ? color : Color.secondary.opacity(0.28))
                            .frame(width: 4, height: CGFloat(7 + index * 3))
                    }
                }
                Text(label.isEmpty ? "PBX · Measuring…" : label)
                    .font(.caption).callspireFontWeight(.semibold)
                    .foregroundStyle(color)
            }
            if !detail.isEmpty {
                Text(detail)
                    .font(.caption2)
                    .foregroundStyle(.secondary)
                    .lineLimit(2)
            }
        }
    }
}

struct CallAudioDevicesSheet: View {
    @EnvironmentObject var state: AppState
    @Environment(\.dismiss) private var dismiss
    @State private var devices: CallAudioDevices?
    @State private var input = ""
    @State private var output = ""
    @State private var busy = false
    @State private var error: String?

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text("Audio Devices").font(.title3).callspireFontWeight(.semibold)
            if let d = devices {
                Form {
                    Picker("Microphone", selection: $input) {
                        ForEach(d.inputs) { Text($0.label).tag($0.id) }
                    }
                    Picker("Speaker", selection: $output) {
                        ForEach(d.outputs) { Text($0.label).tag($0.id) }
                    }
                }
                .callspireGroupedFormStyle()
                .frame(height: 120)
                Text(d.isWebRtc
                     ? "Changes apply immediately to the current WebRTC call."
                     : "SIP audio re-opens on the selected PortAudio devices.")
                    .font(.caption)
                    .foregroundStyle(.secondary)
            } else if let error {
                Text(error).foregroundStyle(.red)
            } else {
                HStack { ProgressView().controlSize(.small); Text("Loading devices…").foregroundStyle(.secondary) }
            }
            HStack {
                Spacer()
                Button("Cancel") { dismiss() }.keyboardShortcut(.cancelAction)
                Button("Apply") {
                    busy = true
                    Task {
                        await state.switchCallAudioDevices(
                            input: input.isEmpty ? nil : input,
                            output: output.isEmpty ? nil : output
                        )
                        busy = false
                        dismiss()
                    }
                }
                .keyboardShortcut(.defaultAction)
                .disabled(devices == nil || busy)
            }
        }
        .padding(20)
        .frame(width: 420)
        .task {
            if let d = await state.loadCallAudioDevices() {
                devices = d
                input = d.inputs.first?.id ?? ""
                output = d.outputs.first?.id ?? ""
            } else {
                error = "Could not enumerate audio devices."
            }
        }
    }
}
