import SwiftUI
import AppKit

struct MainView: View {
    @EnvironmentObject var state: AppState
    @State private var gatewayLeadId = ""
    @State private var leadQuery = ""
    @State private var selectedLead: Int64?

    var body: some View {
        // Stable outer layout (inset + title-bar band) so switching tabs never reflows the window chrome.
        HStack(alignment: .top, spacing: MacTheme.panelGap) {
            FloatingPanel(padding: MacTheme.railPadding) { rail }
                .frame(width: MacTheme.railWidth)
            FloatingPanel { detail }
        }
        .floatingChromeLayout()
        .alert(item: $state.alert) { a in
            Alert(title: Text(a.title), message: Text(a.text), dismissButton: .default(Text("OK")))
        }
        .sheet(item: updatePresentation) { u in UpdateAvailableSheet(info: u).environmentObject(state) }
        .sheet(isPresented: leadPresentation(gateway: true)) {
            GatewayLeadSheet(phone: state.gatewayLeadPhone ?? "", leadId: $gatewayLeadId).environmentObject(state)
        }
        .sheet(isPresented: leadPresentation(gateway: false)) {
            if let request = state.kommoPicker {
                LeadSelectionView(request: request, query: $leadQuery, selected: $selectedLead).environmentObject(state)
            }
        }
        .sheet(isPresented: Binding(get: { state.callDetails != nil }, set: { if !$0 { state.callDetails = nil } })) {
            if let details = state.callDetails {
                CallDetailsView(details: details).environmentObject(state)
            }
        }
        .onChange(of: state.gatewayLeadPhone) { _ in gatewayLeadId = "" }
        .onChange(of: state.kommoPicker != nil) { _ in
            leadQuery = ""
            selectedLead = nil
        }
        .onChange(of: state.callDetails != nil) { open in
            if !open {
                Task { @MainActor in
                    try? await Task.sleep(nanoseconds: 280_000_000)
                    state.flushPendingOutboundCall()
                }
            }
        }
    }

    // Let incoming calls interrupt a sheet without treating the interruption as Skip or Later.
    private var canShowPrompt: Bool {
        state.call == nil && !state.main.hasActiveCall && state.connectionPicker == nil && state.callDetails == nil
    }

    private func leadPresentation(gateway: Bool) -> Binding<Bool> {
        Binding(
            get: { canShowPrompt && (gateway ? state.gatewayLeadPhone != nil :
                                     state.gatewayLeadPhone == nil && state.kommoPicker != nil) },
            set: { visible in
                guard !visible, canShowPrompt else { return }
                if gateway {
                    state.finishLead(LeadSelectionResult(proceed: false, cancelled: true, leadId: nil))
                } else {
                    state.finishKommo(nil)
                }
            }
        )
    }

    private var canShowUpdate: Bool {
        canShowPrompt && state.gatewayLeadPhone == nil && state.kommoPicker == nil
    }

    private var updatePresentation: Binding<UpdateInfo?> {
        Binding(
            get: { canShowUpdate ? state.update : nil },
            set: { if canShowUpdate { state.update = $0 } }
        )
    }

    // MARK: - Icon rail

    private var rail: some View {
        VStack(spacing: 6) {
            avatar
                .padding(.bottom, 10)

            ForEach(AppState.NavItem.allCases) { item in
                RailButton(
                    symbol: item.symbol,
                    selectedSymbol: item.symbolSelected,
                    title: item.title,
                    isSelected: state.selectedNav == item
                ) { state.selectedNav = item }
            }

            Spacer()

            RailButton(symbol: "gearshape", selectedSymbol: "gearshape.fill", title: "Settings", isSelected: false) {
                state.openSettings()
            }
            RailButton(symbol: "text.alignleft", selectedSymbol: "text.alignleft", title: "Logs", isSelected: false) {
                state.openLogs()
            }
        }
        // Traffic lights float over the top of this panel (Telegram layout).
        .padding(.top, MacTheme.trafficLightsInset)
        .padding(.bottom, 12)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }

    private var avatar: some View {
        let line = state.main.main
        return ZStack(alignment: .bottomTrailing) {
            Circle()
                .fill(Color.gray.opacity(0.35))
                .frame(width: 38, height: 38)
                .overlay(Text(initial).font(.headline).foregroundStyle(.white))
            Circle()
                .fill(line.isError ? Color.red : (line.isOnline ? Color.green : Color.gray))
                .frame(width: 11, height: 11)
                .overlay(Circle().strokeBorder(MacTheme.panelFill, lineWidth: 2))
        }
        .help(accountHelp)
    }

    private var accountHelp: String {
        let name = state.main.main.displayName.isEmpty ? "Callspire" : state.main.main.displayName
        let status = state.main.accountText.isEmpty ? state.statusLine : state.main.accountText
        return "\(name) — \(status)"
    }

    private var initial: String {
        let name = state.main.main.displayName.trimmingCharacters(in: .whitespaces)
        return String((name.isEmpty ? "C" : name).prefix(1)).uppercased()
    }

    // MARK: - Detail

    @ViewBuilder
    private var detail: some View {
        switch state.selectedNav {
        case .dialer: DialerWorkspace()
        case .history: HistoryView()
        case .statistics: StatisticsView()
        }
    }
}

private struct DialerWorkspace: View {
    @EnvironmentObject var state: AppState
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.colorScheme) private var colorScheme

    private var choosingLine: Bool { state.call == nil && state.connectionPicker != nil }

    var body: some View {
        GeometryReader { geometry in
            let panelWidth = min(520, geometry.size.width * 0.55)
            VStack(spacing: 0) {
                HStack(spacing: 0) {
                    DialerView(compact: choosingLine || (state.call != nil && geometry.size.height < 720))
                        .frame(maxWidth: .infinity, maxHeight: .infinity)

                    if choosingLine, let request = state.connectionPicker {
                        ConnectionSelectionPanel(request: request.value)
                            .id(request.id)
                            .padding(22)
                            .frame(maxWidth: .infinity, maxHeight: .infinity)
                            .background { panelSurface }
                            .frame(width: max(0, panelWidth - 24), height: max(0, min(460, geometry.size.height - 32)))
                            .padding(.trailing, 24)
                            .transition(.offset(x: 24).combined(with: .opacity))
                    }
                }

                if let call = state.call {
                    CallView(info: call, compact: geometry.size.width < 920)
                        .id(call.sessionId)
                        .frame(maxWidth: 1280)
                        .padding(.horizontal, 18)
                        .padding(.bottom, 18)
                        .transition(.move(edge: .bottom).combined(with: .opacity))
                }
            }
            .frame(width: geometry.size.width, height: geometry.size.height)
        }
        .animation(reduceMotion ? nil : .easeInOut(duration: 0.24), value: choosingLine)
        .animation(reduceMotion ? nil : .easeOut(duration: 0.25), value: state.call?.sessionId)
    }

    private var panelSurface: some View {
        let shape = RoundedRectangle(cornerRadius: 16, style: .continuous)
        let dark = colorScheme == .dark
        return shape.fill(LinearGradient(
            colors: [.black.opacity(dark ? 0.10 : 0.045), .black.opacity(dark ? 0.04 : 0.018)],
            startPoint: .top, endPoint: .bottom
        ))
            .overlay { shape.strokeBorder(Color.primary.opacity(dark ? 0.075 : 0.06), lineWidth: 1) }
            .accessibilityHidden(true)
    }
}

/// Large icon-only navigation button with tooltip (labels hidden by design).
private struct RailButton: View {
    let symbol: String
    let selectedSymbol: String
    let title: String
    let isSelected: Bool
    let action: () -> Void
    @State private var hover = false

    var body: some View {
        Button(action: action) {
            Image(systemName: isSelected ? selectedSymbol : symbol)
                .font(.system(size: 21, weight: .regular))
                .frame(width: 46, height: 46)
                .foregroundStyle(isSelected ? Color.primary : Color.secondary)
                .background(
                    RoundedRectangle(cornerRadius: 11)
                        .fill(isSelected ? MacTheme.selectionFill : (hover ? MacTheme.hoverFill : Color.clear))
                )
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .onHover { hover = $0 }
        .help(title)
        .accessibilityLabel(title)
    }
}
