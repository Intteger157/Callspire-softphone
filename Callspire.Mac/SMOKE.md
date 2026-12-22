# macOS smoke checklist (SwiftUI + sidecar)

After `Callspire.Mac/Scripts/package-dmg.sh --arch arm64`:

1. Main window — Telegram-style chrome with traffic lights on the same grey backdrop as the floating panels. Check the left icon rail, avatar, online dot, Dialer, Call History, Call Statistics, Settings and Logs. Switching tabs should keep the window frame stable. Calls stay in the dialer without a separate window.
2. Dialer — line status rows (● text, reconnect ↻), AmoCRM row, number field with backspace, Caller ID picker, keypad, green Call (split buttons when both lines are up).
3. Check the bottom call bar at 900 × 600 and 1120 × 720 in both appearances. Confirm that the bar slides up in 250 ms and respects Reduce Motion. Verify the number, status, timer, transport, recording indicator, quality tooltip and Kommo contact and deal. Long names must leave room for the red hang-up button. Incoming calls offer Answer and Decline.
   - Repeat these call scenarios on Windows and macOS. Receive SIP and WebRTC calls with the app minimized, in History with details open, and during line selection. The dialer comes forward with one bar, the number, red Decline on the left and green Answer on the right. No outgoing call should be queued.
   - Check an unknown number, a named contact with a slow deal lookup, and a long name. The contact appears before the deal. An unmatched incoming number shows no CRM placeholder. The next call must never display the previous contact.
   - Interrupt manual lead selection with an incoming call. Check that the selected lead remains available after the call and that no selection was submitted automatically.
   - Answer a SIP call and a WebRTC call. The status changes from purple to green and the main keypad sends DTMF. Test digits, star and hash with the mouse and keyboard. Confirm that the original number stays intact. Toggle number entry and return to tones. Duplicate connection events must preserve the timer and keypad selection.
   - For PBX originate calls, check that connecting the callback does not start the conversation timer or enable DTMF. Check the transition when the destination answers and when it never answers.
   - Check the mute highlight and audio device selection. Hold turns the status orange and blocks tones until resume. Switch to History and back during the call. Ending the call removes the bar and restores number entry.
4. Call History — cards with direction icon, badge, time, duration, coloured status, green call-back; "Clear History" asks for confirmation; drill-down chip with "Show all".
5. Call Details sheet — Call Information (+Copy), Timing Information, AmoCRM (lead link, contact name lookup, upload status), Send result to CRM (Play / Retry upload via Gateway), Technical Details tabs All/AmoCRM/WebRTC/SIP + Copy, Close.
6. Statistics — Period / Connection / Direction filters (custom range pickers), KPI cards (click → history drill-down), Calls by day + Activity by hour charts, Outcome breakdown, SIP vs WebRTC, AmoCRM lines (clickable), Outbound Caller ID, Top numbers, Export CSV (save panel → Finder reveal).
7. Settings window (⌘,) — Connection (Primary card, transport segmented, Test Connection, Save and Connect, Turn settings disclosure, Add additional connection), Audio (devices / codec / ringtone + preview, Save Audio Settings), General (Call Recording switch, Open Recordings Folder), Appearance (theme → Apply Theme live), Advanced (diagnostics), Integrations (Kommo switch, Gateway/Local source, OAuth authorize, Upload recordings, Manual lead; PBX Gateway URL/extension, Authorize → browser → `callspire://cdr-auth?token=…` → ● Connected, Clear settings), About (version, Check for Updates). Unsaved edits are not clobbered by `settingsChanged`; Close warns when dirty.
8. `callspire://call?number=123` from a browser focuses the app and fills the dialer; `tel:` links work too.
9. PBX Gateway **provision link** (`callspire://provision?token=…&proxy=…`) from a browser configures the extension and reconnects (same flow as Windows).
10. App icon visible in Dock/Finder and in Settings → About; DMG shows drag-to-Applications layout.
9. Sleep/wake — SIP reconnects; WebRTC host reset does not crash.
10. Logs window (⇧⌘L) — snapshot on open, live tail, filter, Copy, Clear, Open Folder; streaming stops when closed.
11. Test an incoming call with the update sheet open and an update arriving during a call. Verify that the sheet stays out of the way until the call and any pending lead selection finish. Dismissing the update with Later must keep it dismissed.
