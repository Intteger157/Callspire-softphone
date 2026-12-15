#if WINDOWS
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Softphone
{
    public partial class MainWindow
    {
        private sealed record OutgoingCallRoute(
            ConnectionSelectionWindow.ConnectionType Connection, string LineName, string? CallerId = null,
            string? CallerIdName = null)
        {
            public string Label => CallerId ?? LineName;
            public string Detail => CallerId == null ? "Default caller ID"
                : string.IsNullOrWhiteSpace(CallerIdName) ? LineName : $"{LineName} · {CallerIdName}";
            public string PickerName => string.IsNullOrWhiteSpace(CallerIdName) ? Label : CallerIdName;
            public string PickerDetail => string.IsNullOrWhiteSpace(CallerIdName) ? Detail : $"{CallerId} · {LineName}";
        }

        private ContextMenu? _historyCallMenu;
        private bool _startingHistoryCall;

        private void CallFromHistoryButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: string phoneNumber } button)
                ShowHistoryCallMenu(button, phoneNumber);
        }

        internal void ShowHistoryCallMenu(Button button, string phoneNumber)
        {
            if (string.IsNullOrWhiteSpace(phoneNumber) || _startingHistoryCall)
                return;

            if (CallHandlingHelpers.FindExistingCallWindow() is CallWindow activeCall)
            {
                activeCall.FocusCall();
                return;
            }

            CloseHistoryCallMenu();
            var routes = GetOutgoingCallRoutes();
            if (routes.Count == 0)
            {
                CustomMessageBox.Show("No active connections are available. Connect a line and try again.",
                    "No Active Connection", MessageBoxButton.OK, MessageBoxImage.Warning, this);
                return;
            }

            var menu = new ContextMenu
            {
                Style = (Style)HistoryListPane.FindResource("HistoryCallerMenu"),
                PlacementTarget = button,
                Placement = PlacementMode.Custom,
                CustomPopupPlacementCallback = PlaceHistoryCallMenu,
                StaysOpen = false
            };
            AutomationProperties.SetName(menu, "Choose outgoing caller ID or line");
            var itemStyle = (Style)HistoryListPane.FindResource("HistoryCallerMenuItem");
            foreach (var route in routes)
            {
                var heading = new StackPanel();
                var label = new TextBlock { Text = route.Label, FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
                label.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
                var detail = new TextBlock { Text = route.Detail, FontSize = 11, Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap };
                detail.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                heading.Children.Add(label);
                heading.Children.Add(detail);

                var entry = new MenuItem { Header = heading, Style = itemStyle };
                AutomationProperties.SetName(entry, $"{route.Label}, {route.Detail}");
                entry.Click += async (_, _) => await StartHistoryCallAsync(phoneNumber, route);
                menu.Items.Add(entry);
            }

            menu.Closed += (_, _) =>
            {
                if (ReferenceEquals(_historyCallMenu, menu))
                    _historyCallMenu = null;
            };
            _historyCallMenu = menu;
            menu.IsOpen = true;
        }

        private List<OutgoingCallRoute> GetOutgoingCallRoutes()
        {
            TryLoadConnectionDisplayNames(out string mainName, out string secondaryName);
            var routes = new List<OutgoingCallRoute>();
            if (IsMainConnectionReady())
            {
                if (CanUseOutgoingCallerIds())
                {
                    foreach (var number in _allowedCallerIds)
                    {
                        var name = _callerIdItems.FirstOrDefault(item => item.Number == number)?.Name;
                        routes.Add(new OutgoingCallRoute(ConnectionSelectionWindow.ConnectionType.Main, mainName, number, name));
                    }
                }
                else
                {
                    routes.Add(new OutgoingCallRoute(ConnectionSelectionWindow.ConnectionType.Main, mainName));
                }
            }

            if (IsSecondConnectionConnected())
                routes.Add(new OutgoingCallRoute(ConnectionSelectionWindow.ConnectionType.Secondary, secondaryName));

            return routes;
        }

        private bool CanUseOutgoingCallerIds() =>
            _mikoPbxCdrService != null && _allowedCallerIds.Count > 0 &&
            (!ShouldUseWebRtcForConnection(secondary: false) ||
             (GetWebRtcConfigForConnection(secondary: false) is WebRtcConfig config && !HasOriginateExtensionMismatch(config)));

        private bool IsOutgoingCallRouteAvailable(OutgoingCallRoute route) =>
            (route.Connection == ConnectionSelectionWindow.ConnectionType.Main
                ? IsMainConnectionReady() : IsSecondConnectionConnected()) &&
            (route.CallerId == null || (CanUseOutgoingCallerIds() && _allowedCallerIds.Contains(route.CallerId)));

        private async Task StartHistoryCallAsync(string phoneNumber, OutgoingCallRoute route)
        {
            CloseHistoryCallMenu();
            if (_startingHistoryCall)
                return;

            if (!IsOutgoingCallRouteAvailable(route))
            {
                CustomMessageBox.Show("The selected line or caller ID is no longer available. Open the call menu again to see the available options.",
                    "Call Option Unavailable", MessageBoxButton.OK, MessageBoxImage.Warning, this);
                return;
            }

            _startingHistoryCall = true;
            try
            {
                await PerformCallWithConnection(phoneNumber, null, route.Connection, route.CallerId);
            }
            finally
            {
                _startingHistoryCall = false;
            }
        }

        private void CloseHistoryCallMenu()
        {
            if (_historyCallMenu != null)
                _historyCallMenu.IsOpen = false;
        }

        private static CustomPopupPlacement[] PlaceHistoryCallMenu(Size popupSize, Size targetSize, Point offset)
        {
            double x = targetSize.Width - popupSize.Width + offset.X;
            return new[]
            {
                new CustomPopupPlacement(new Point(x, targetSize.Height + 5 + offset.Y), PopupPrimaryAxis.Vertical),
                new CustomPopupPlacement(new Point(x, -popupSize.Height - 5 + offset.Y), PopupPrimaryAxis.Vertical)
            };
        }
    }
}
#endif
