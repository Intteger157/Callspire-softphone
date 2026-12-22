import SwiftUI

/// Session controls stay in the dialer while the sidecar owns the call.
struct CallView: View {
    @EnvironmentObject var state: AppState
    @Environment(\.colorScheme) private var colorScheme
    let info: CallWindowInfo
    let compact: Bool
    @State private var showAudioDevices = false
    @State private var kommo: ActiveCallKommoContext?

    private var call: CallState { info.state }
    private var title: String { info.phoneNumber.isEmpty ? call.callerDisplay : info.phoneNumber }
    private var violet: Color {
        colorScheme == .dark ? Color(red: 0.80, green: 0.66, blue: 1) : Color(red: 0.46, green: 0.22, blue: 0.73)
    }
    private var buttonSize: CGFloat { compact ? 42 : 48 }

    private var callerName: String? {
        if let name = kommo?.contactName, !name.isEmpty { return name }
        let display = call.callerDisplay
        let suffix = " (\(info.phoneNumber))"
        let name = display.hasSuffix(suffix) ? String(display.dropLast(suffix.count)) : display
        return name.isEmpty || name == title ? nil : name
    }

    private var hasCrmDetails: Bool {
        state.main.amoCrmConfigured &&
            (!info.isIncoming || callerName != nil || kommo?.leadId != nil || info.kommoLeadId != nil)
    }

    var body: some View {
        HStack(spacing: compact ? 12 : 18) {
            if !compact {
                Image(systemName: info.isIncoming ? "phone.arrow.down.left" : "phone.arrow.up.right")
                    .font(.system(size: 22, weight: .medium))
                    .foregroundStyle(violet)
                    .frame(width: 52, height: 52)
                    .background(violet.opacity(0.14), in: Circle())
                    .accessibilityLabel(info.isIncoming ? "Incoming call" : "Outgoing call")
            }
            callDetails
                .frame(minWidth: 188, maxWidth: compact ? 216 : 256, alignment: .leading)

            if hasCrmDetails {
                Divider().frame(height: 50)
                crmDetails
            } else {
                Spacer(minLength: 0)
            }

            actions.fixedSize()
        }
        .padding(.horizontal, compact ? 14 : 22)
        .padding(.vertical, 15)
        .frame(maxWidth: .infinity, minHeight: 100)
        .background(Color.primary.opacity(0.055), in: RoundedRectangle(cornerRadius: 18, style: .continuous))
        .overlay {
            RoundedRectangle(cornerRadius: 18, style: .continuous)
                .strokeBorder(MacTheme.separator.opacity(0.6), lineWidth: 1)
        }
        .task(id: state.main.amoCrmConfigured) {
            kommo = nil
            guard state.main.amoCrmConfigured else { return }
            let context = await state.loadActiveCallKommoContext(info.sessionId)
            if !Task.isCancelled { kommo = context }
        }
    }

    private var callDetails: some View {
        VStack(alignment: .leading, spacing: 5) {
            Text(title)
                .font(.system(size: compact ? 18 : 21, weight: .semibold, design: .rounded))
                .lineLimit(1)
                .minimumScaleFactor(0.7)
                .help(title)
                .callspireTextSelectionEnabled()
            if !state.main.amoCrmConfigured, let callerName {
                Text(callerName).font(.callout).lineLimit(1).help(callerName)
            }
            HStack(spacing: 7) {
                Circle().fill(toneColor).frame(width: 7, height: 7)
                Text(status)
                    .font(.callout).callspireFontWeight(.medium)
                    .foregroundStyle(toneColor)
                    .lineLimit(2)
                    .help(status)
                if !call.timerText.isEmpty {
                    Text(call.timerText)
                        .font(.system(.callout, design: .monospaced))
                        .fixedSize()
                }
                if call.showLinkQuality {
                    qualityBars
                }
            }

            HStack(spacing: 6) {
                TransportBadge(label: info.transportLabel, isWebRtc: info.isWebRtc)
                if !info.connectionLabel.isEmpty {
                    Text(info.connectionLabel)
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                        .help(info.connectionLabel)
                }
                if call.isRecordingIndicatorVisible {
                    Label("REC", systemImage: "record.circle.fill")
                        .font(.caption2).callspireFontWeight(.bold)
                        .foregroundStyle(.white)
                        .padding(.horizontal, 7).padding(.vertical, 2)
                        .background(Color.red, in: Capsule())
                        .fixedSize()
                }
            }
        }
    }

    private var crmDetails: some View {
        HStack(alignment: .top, spacing: 9) {
            if !compact {
                Image(systemName: "briefcase").font(.body).foregroundStyle(violet)
            }
            VStack(alignment: .leading, spacing: 4) {
                Text("amoCRM").font(.caption).callspireFontWeight(.semibold)
                if let name = callerName {
                    Text(name).font(.system(size: 16, weight: .semibold)).help(name)
                }
                if let deal {
                    Text(deal).font(.caption).foregroundStyle(.secondary).help(deal)
                }
            }
            .lineLimit(1)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private var deal: String? {
        if let name = kommo?.leadName, !name.isEmpty { return name }
        if let id = kommo?.leadId ?? info.kommoLeadId { return "Deal #\(id)" }
        if info.isIncoming && !call.wasAnswered { return nil }
        return state.settings.kommoLeadSelection ? "Choose a deal after the call" : "Deal determined after the call"
    }

    @ViewBuilder
    private var actions: some View {
        if call.showIncomingButtons {
            HStack(spacing: 12) {
                callButton("Decline") { state.callVerb("reject") }
                callButton("Answer", answering: true) { state.callVerb("answer") }
                    .keyboardShortcut(.defaultAction)
            }
            .disabled(call.incomingActionPending == true)
            .opacity(call.incomingActionPending == true ? 0.5 : 1)
        } else if call.showHangupButton || call.showControls {
            HStack(spacing: compact ? 7 : 10) {
                HStack(spacing: compact ? 7 : 10) {
                    control(call.isMuted ? "Unmute" : "Mute", symbol: call.isMuted ? "mic.slash.fill" : "mic.fill",
                            highlight: call.isMuted ? violet : nil) { state.callVerb("toggleMute") }
                    control(call.isOnHold ? "Resume" : "Hold", symbol: call.isOnHold ? "play.fill" : "pause.fill",
                            highlight: call.isOnHold ? .orange : nil) { state.callVerb("toggleHold") }
                    control("Audio devices", symbol: "speaker.wave.2.fill") { showAudioDevices = true }
                        .popover(isPresented: $showAudioDevices, arrowEdge: .bottom) {
                            CallAudioDevicesSheet().environmentObject(state)
                        }
                    control(call.usesToneKeypad ? "Switch to number entry" : "Send tones",
                            symbol: "circle.grid.3x3.fill", highlight: call.usesToneKeypad ? violet : nil) {
                        state.callVerb("toggleKeypad")
                    }
                }
                .disabled(!call.showControls)
                .opacity(call.showControls ? 1 : 0.45)

                if call.showHangupButton {
                    callButton("End call") { state.callVerb("hangup") }
                        .keyboardShortcut(.escape, modifiers: [])
                        .padding(.leading, compact ? 4 : 12)
                }
            }
        }
    }

    private func control(_ title: String, symbol: String, highlight: Color? = nil,
                         action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: symbol)
                .font(.system(size: 18, weight: .medium))
                .foregroundStyle(highlight == nil ? Color.primary : MacTheme.panelFill)
                .frame(width: buttonSize, height: buttonSize)
                .background(highlight ?? Color.primary.opacity(0.08), in: RoundedRectangle(cornerRadius: 13))
                .contentShape(Rectangle())
        }
        .buttonStyle(PressScaleStyle())
        .accessibilityLabel(title)
        .help(title)
    }

    private func callButton(_ title: String, answering: Bool = false, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            HStack(spacing: 8) {
                Image(systemName: answering ? "phone.fill" : "phone.down.fill")
                    .font(.system(size: 18, weight: .medium))
                if !compact { Text(title).font(.body).callspireFontWeight(.semibold) }
            }
            .foregroundStyle(.white)
            .frame(width: compact ? 52 : 116, height: buttonSize)
            .background(answering ? Color.green : Color.red, in: RoundedRectangle(cornerRadius: 13))
            .contentShape(Rectangle())
        }
        .buttonStyle(PressScaleStyle())
        .accessibilityLabel(title)
        .help(title)
    }

    private var status: String { call.isOnHold && call.showControls ? "On hold" : call.statusText }

    private var toneColor: Color {
        if call.statusTone == "bad" { return .red }
        if call.isOnHold && call.showControls { return .orange }
        if call.wasAnswered && call.showControls { return .green }
        return call.statusTone == "good" ? violet : .secondary
    }

    private var qualityBars: some View {
        let label = call.linkQualityLabel.isEmpty ? "PBX · Measuring…" : call.linkQualityLabel
        let description = [label, call.linkQualityDetail].filter { !$0.isEmpty }.joined(separator: "\n")
        return HStack(alignment: .bottom, spacing: 2) {
            ForEach(0..<4, id: \.self) { index in
                RoundedRectangle(cornerRadius: 1, style: .continuous)
                    .fill(index < call.linkQualityBars ? qualityColor : Color.secondary.opacity(0.28))
                    .frame(width: 4, height: CGFloat(7 + index * 3))
            }
        }
        .help(description)
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(description)
    }

    private var qualityColor: Color {
        switch call.linkQualityLevel {
        case "excellent", "good": return .green
        case "fair": return .orange
        case "poor": return .red
        default: return .secondary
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
