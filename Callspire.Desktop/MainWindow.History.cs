#if WINDOWS
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Softphone.AppHost.ViewModels;

namespace Softphone
{
    public partial class MainWindow
    {
        private sealed record HistoryColumns(bool ShowCrm)
        {
            public GridLength NumberWidth => new(ShowCrm ? 2 : 1, GridUnitType.Star);
            public double NumberMinWidth => ShowCrm ? 114 : 0;
            public GridLength CrmWidth => ShowCrm ? new GridLength(2.4, GridUnitType.Star) : new GridLength(0);
            public GridLength DateWidth => ShowCrm ? new GridLength(1.15, GridUnitType.Star) : new GridLength(140);
            public GridLength ResultWidth => ShowCrm ? new GridLength(1.8, GridUnitType.Star) : new GridLength(204);
            public Visibility CrmVisibility => ShowCrm ? Visibility.Visible : Visibility.Collapsed;
        }

        private sealed class HistoryRow(CallHistoryItem call, HistoryColumns columns) : ObservableObject
        {
            private bool _isSelected;
            private bool _useShortDate;

            public CallHistoryItem CallItem { get; } = call;
            public HistoryColumns Columns { get; } = columns;
            public string PhoneNumber => CallItem.PhoneNumber;
            public string Digits { get; } = PhoneNumberHelper.DigitsOnly(call.PhoneNumber);
            public string NormalizedDigits { get; } = PhoneNumberHelper.NormalizeDigitsForSearch(call.PhoneNumber);
            public string CallActionLabel => $"Call {PhoneNumber}";
            public string TransportLabel => CallItem.Transport == CallTransport.WebRtc ? "WebRTC" : "SIP";
            public string Status => CallStatusPresentation.FormatSummary(CallItem);
            public Brush StatusColor => CallStatusPresentation.GetForegroundBrush(CallItem);
            public string ExactCallTimeText => CallItem.CallTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            public string CallTimeText => _useShortDate ? CallItem.CallTime.ToString("MMM d, HH:mm", CultureInfo.InvariantCulture) : ExactCallTimeText;
            public string DurationText => CallItem.Duration is TimeSpan duration ? duration.ToString(@"mm\:ss") : "-";
            public string CallDirectionIcon => CallItem.IsIncoming ? "CallInbound" : "CallOutbound";
            public string CallDirection => CallItem.IsIncoming ? "Incoming call" : "Outgoing call";
            public Brush CallDirectionColor => CallItem.IsIncoming ? Brushes.DodgerBlue : Brushes.MediumSeaGreen;
            public string? ContactName => CallItem.AmoCrmSnapshot?.ContactName;
            public string? DealName => CallItem.AmoCrmLeadId is > 0 and long leadId
                ? CallItem.AmoCrmSnapshot?.GetDealName(leadId) ?? $"Deal #{leadId}" : null;
            public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
            public bool UseShortDate
            {
                set
                {
                    if (Set(ref _useShortDate, value))
                        OnPropertyChanged(nameof(CallTimeText));
                }
            }
            internal bool LookupStarted { get; set; }

            internal void RefreshCrmDisplay()
            {
                OnPropertyChanged(nameof(ContactName));
                OnPropertyChanged(nameof(DealName));
            }
        }

        private readonly record struct HistoryCrmKey(
            string Phone, long? LeadId, bool LookupContact, AmoCrmService? Client, MikoPbxCdrService? Gateway);

        private readonly Dictionary<HistoryCrmKey, (DateTime Expires, Task<KommoCallContext> Lookup)> _historyCrmLookups = new();
        private readonly SemaphoreSlim _historyCrmSlots = new(3);
        private readonly HashSet<HistoryRow> _visibleHistoryCrmRows = new();
        private bool _historyCrmRefreshQueued;
        private bool _historySearchOpen;
        private CallDetailsPane? _historyDetails;
        private Border? _historyDetailsRow;

        private void OpenHistoryCallDetails(CallHistoryItem call, Border? row = null)
        {
            if (HistoryView.Visibility != Visibility.Visible)
            {
                ShowView(HistoryView);
                LoadCallHistory();
            }

            CloseHistoryCallMenu();
            if (_historyDetails?.Matches(call) != true)
            {
                _historyDetails?.Dispose();
                _historyDetails = new CallDetailsPane(this, call, IsAmoCrmIntegrationEnabled());
                _historyDetails.DismissRequested += CloseHistoryCallDetails;
                HistoryDetailsHost.Content = _historyDetails;
            }

            _historyDetailsRow = row;
            HistoryDetailsHost.Visibility = Visibility.Visible;
            UpdateHistoryDetailsLayout();
            UpdateHistorySelection();
            _historyDetails.FocusHeading();
        }

        private void CloseHistoryCallDetails() => CloseHistoryCallDetails(restoreFocus: true);

        private void CloseHistoryCallDetails(bool restoreFocus)
        {
            if (_historyDetails == null)
                return;

            _historyDetails.Dispose();
            _historyDetails = null;
            HistoryDetailsHost.Content = null;
            HistoryDetailsHost.Visibility = Visibility.Collapsed;
            UpdateHistoryDetailsLayout();
            UpdateHistorySelection();
            if (restoreFocus && _historyDetailsRow?.Focus() != true)
                HistorySearchButton.Focus();
            _historyDetailsRow = null;
        }

        private void HistoryView_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateHistoryDetailsLayout();

        private void UpdateHistoryDetailsLayout()
        {
            if (HistoryDetailsHost == null)
                return;

            bool open = _historyDetails != null;
            bool compact = open && HistoryView.ActualWidth < 1030;
            HistoryListPane.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            Grid.SetColumn(HistoryDetailsHost, compact ? 0 : 1);
            HistoryDetailsColumn.Width = open && !compact
                ? new GridLength(Math.Clamp(HistoryView.ActualWidth * 0.41, 420, 480))
                : new GridLength(0);
            _historyDetails?.SetCompact(compact);
        }

        private void UpdateHistorySelection()
        {
            if (HistoryItemsControl.ItemsSource is IEnumerable<HistoryRow> rows)
                foreach (var row in rows)
                {
                    row.IsSelected = _historyDetails?.Matches(row.CallItem) == true;
                    row.UseShortDate = _historyDetails != null;
                }
        }

        private void BindCallHistory(List<CallHistoryItem> history)
        {
            CloseHistoryCallMenu();
            bool hasScope = !string.IsNullOrWhiteSpace(_historyFilterCaption);
            HistoryFilterHintTextBlock.Text = hasScope ? $"Filtered view: {_historyFilterCaption}" : "";
            HistoryFilterHintTextBlock.Visibility = hasScope ? Visibility.Visible : Visibility.Collapsed;
            ClearHistoryButton.IsEnabled = history.Count > 0;

            var columns = new HistoryColumns(IsAmoCrmIntegrationEnabled());
            HistoryItemsControl.Tag = columns;
            HistoryItemsControl.ItemsSource = history.Select(call => new HistoryRow(call, columns)).ToList();
            UpdateHistorySelection();
            ApplyHistoryNumberSearch();
        }

        private void HistorySearchButton_Click(object sender, RoutedEventArgs e)
        {
            if (_historySearchOpen)
            {
                CloseHistorySearch();
                return;
            }

            CloseHistoryCallMenu();
            AnimateHistorySearch(open: true);
            HistorySearchButton.ToolTip = "Close number search";
            AutomationProperties.SetName(HistorySearchButton, "Close number search");
            HistorySearchBox.Focus();
        }

        private void HistoryView_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape)
                return;

            if (_historyDetails != null && !HistorySearchBox.IsKeyboardFocusWithin)
            {
                e.Handled = true;
                CloseHistoryCallDetails();
            }
            else if (_historySearchOpen)
            {
                e.Handled = true;
                CloseHistorySearch();
            }
        }

        private void CloseHistorySearch()
        {
            AnimateHistorySearch(open: false);
            HistorySearchBox.Clear();
            HistorySearchButton.ToolTip = "Search by number";
            AutomationProperties.SetName(HistorySearchButton, "Search call history");
            HistorySearchButton.Focus();
        }

        private void AnimateHistorySearch(bool open)
        {
            double currentWidth = HistorySearchPanel.Visibility == Visibility.Visible ? HistorySearchPanel.Width : 0;
            _historySearchOpen = open;
            HistorySearchPanel.IsHitTestVisible = open;

            if (!SystemParameters.ClientAreaAnimation)
            {
                HistorySearchPanel.BeginAnimation(WidthProperty, null);
                HistorySearchPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                return;
            }

            HistorySearchPanel.Visibility = Visibility.Visible;
            var change = new DoubleAnimation(currentWidth, open ? HistorySearchField.Width : 0,
                TimeSpan.FromMilliseconds(open ? 190 : 140))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = open ? FillBehavior.Stop : FillBehavior.HoldEnd
            };
            if (!open)
            {
                change.Completed += (_, _) =>
                {
                    if (!_historySearchOpen)
                    {
                        HistorySearchPanel.Visibility = Visibility.Collapsed;
                        HistorySearchPanel.BeginAnimation(WidthProperty, null);
                    }
                };
            }

            HistorySearchPanel.BeginAnimation(WidthProperty, change);
        }

        private void HistorySearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyHistoryNumberSearch(resetScroll: true);

        private void ApplyHistoryNumberSearch(bool resetScroll = false)
        {
            if (HistoryItemsControl?.ItemsSource == null)
                return;

            CloseHistoryCallMenu();
            var query = HistorySearchBox.Text.Trim();
            var digits = PhoneNumberHelper.DigitsOnly(query);
            var normalizedDigits = PhoneNumberHelper.NormalizeDigitsForSearch(query);
            HistoryItemsControl.Items.Filter = query.Length == 0 ? null
                : item => item is HistoryRow row && digits.Length > 0 &&
                    (row.Digits.Contains(digits, StringComparison.Ordinal) ||
                     row.NormalizedDigits.Contains(normalizedDigits, StringComparison.Ordinal));

            bool hasRows = !HistoryItemsControl.Items.IsEmpty;
            HistoryTable.Visibility = hasRows ? Visibility.Visible : Visibility.Collapsed;
            EmptyHistoryTextBlock.Text = query.Length == 0 ? "No call history" : "No matching calls";
            EmptyHistoryTextBlock.Visibility = hasRows ? Visibility.Collapsed : Visibility.Visible;
            if (resetScroll)
                HistoryScrollViewer.ScrollToTop();
            QueueVisibleHistoryCrmLookup();
        }

        private void HistoryScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e) => QueueVisibleHistoryCrmLookup();

        private void QueueVisibleHistoryCrmLookup()
        {
            if (_historyCrmRefreshQueued || HistoryListPane?.IsVisible != true)
                return;

            _historyCrmRefreshQueued = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(LoadVisibleHistoryCrm));
        }

        private void LoadVisibleHistoryCrm()
        {
            _historyCrmRefreshQueued = false;
            _visibleHistoryCrmRows.Clear();
            if (!HistoryListPane.IsVisible || HistoryItemsControl.Tag is not HistoryColumns { ShowCrm: true }
                || (_amoCrmService == null && _mikoPbxCdrService == null)
                || HistoryItemsControl.ItemContainerGenerator.ContainerFromIndex(0) is not FrameworkElement { ActualHeight: > 0 } firstRow)
                return;

            // History rows have the same height because each cell fits in two lines.
            int first = Math.Max(0, (int)Math.Floor(HistoryScrollViewer.VerticalOffset / firstRow.ActualHeight));
            int last = Math.Min(HistoryItemsControl.Items.Count,
                (int)Math.Ceiling((HistoryScrollViewer.VerticalOffset + HistoryScrollViewer.ViewportHeight) / firstRow.ActualHeight));
            for (int i = first; i < last; i++)
                _visibleHistoryCrmRows.Add((HistoryRow)HistoryItemsControl.Items[i]);

            foreach (var row in _visibleHistoryCrmRows)
            {
                if (!row.LookupStarted && NeedsHistoryCrmLookup(row.CallItem))
                    _ = FillHistoryCrmAsync(row);
            }
        }

        private async Task FillHistoryCrmAsync(HistoryRow row)
        {
            row.LookupStarted = true;
            await _historyCrmSlots.WaitAsync();
            try
            {
                if (!HistoryListPane.IsVisible || !_visibleHistoryCrmRows.Contains(row) ||
                    !ReferenceEquals(row.Columns, HistoryItemsControl.Tag))
                {
                    row.LookupStarted = false;
                    return;
                }

                await LoadHistoryCrmAsync(row.CallItem);
            }
            catch (Exception ex)
            {
                Log($"[History] amoCRM lookup failed: {ex.Message}");
            }
            finally
            {
                _historyCrmSlots.Release();
            }
        }

        private static bool NeedsHistoryCrmLookup(CallHistoryItem call) =>
            string.IsNullOrWhiteSpace(call.AmoCrmSnapshot?.ContactName) || NeedsHistoryDealName(call);

        private static bool NeedsHistoryDealName(CallHistoryItem call) =>
            call.AmoCrmLeadId is > 0 && string.IsNullOrWhiteSpace(call.AmoCrmSnapshot?.GetDealName(call.AmoCrmLeadId));

        internal async Task LoadHistoryCrmAsync(CallHistoryItem call)
        {
            if (!NeedsHistoryCrmLookup(call) || (_amoCrmService == null && _mikoPbxCdrService == null))
                return;

            bool lookupContact = string.IsNullOrWhiteSpace(call.AmoCrmSnapshot?.ContactName);
            long? leadId = NeedsHistoryDealName(call) ? call.AmoCrmLeadId : null;
            var phone = PhoneNumberHelper.NormalizeDigitsForSearch(call.PhoneNumber);
            var key = new HistoryCrmKey(phone.Length > 0 ? phone : call.PhoneNumber, leadId, lookupContact,
                _amoCrmService, _mikoPbxCdrService);
            var now = DateTime.UtcNow;
            foreach (var expired in _historyCrmLookups.Where(entry => entry.Value.Lookup.IsCompleted && entry.Value.Expires <= now)
                         .Select(entry => entry.Key).ToArray())
                _historyCrmLookups.Remove(expired);

            if (!_historyCrmLookups.TryGetValue(key, out var cached))
            {
                var lookup = KommoContactDirectory.LookupCallContextAsync(
                    call.PhoneNumber, key.Client, key.Gateway, leadId, resolveAutomaticLead: false, lookupContact: lookupContact);
                cached = (now.AddMinutes(5), lookup);
                _historyCrmLookups.Add(key, cached);
            }

            var match = await cached.Lookup;
            var snapshot = new CallHistoryCrmSnapshot(match.ContactName, match.ContactId, match.LeadId, match.LeadName);
            if (_callHistoryService.RememberAmoCrmSnapshot(call, snapshot) &&
                HistoryItemsControl.ItemsSource is IEnumerable<HistoryRow> rows)
                rows.FirstOrDefault(row => ReferenceEquals(row.CallItem, call))?.RefreshCrmDisplay();
        }

        private void ClearHistoryButton_Click(object sender, RoutedEventArgs e)
        {
            if (HistoryClearOverlay.Visibility == Visibility.Visible || !ClearHistoryButton.IsEnabled)
                return;

            CloseHistoryCallMenu();
            WindowSurface.IsEnabled = false;
            HistoryClearOverlay.Visibility = Visibility.Visible;
            if (SystemParameters.ClientAreaAnimation)
            {
                var duration = TimeSpan.FromMilliseconds(150);
                HistoryClearOverlay.BeginAnimation(OpacityProperty,
                    new DoubleAnimation(0, 1, duration) { FillBehavior = FillBehavior.Stop });
                HistoryClearSlide.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(6, 0, duration) { FillBehavior = FillBehavior.Stop });
            }
            CancelHistoryClearButton.Focus();
        }

        private void CancelHistoryClearButton_Click(object sender, RoutedEventArgs e) => CloseHistoryClearOverlay();

        private void HistoryClearOverlay_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape)
                return;

            e.Handled = true;
            CloseHistoryClearOverlay();
        }

        private void ConfirmHistoryClearButton_Click(object sender, RoutedEventArgs e)
        {
            if (HistoryClearOverlay.Visibility != Visibility.Visible)
                return;

            CloseHistoryClearOverlay(restoreFocus: false);
            CloseHistoryCallDetails(restoreFocus: false);
            _callHistoryService.ClearHistory();
            _historyViewFilteredCalls = null;
            _historyFilterCaption = null;
            _historyCrmLookups.Clear();
            HistorySearchBox.Clear();
            LoadCallHistory();
            HistorySearchButton.Focus();
        }

        private void CloseHistoryClearOverlay(bool restoreFocus = true)
        {
            if (HistoryClearOverlay?.Visibility != Visibility.Visible)
                return;

            HistoryClearOverlay.Visibility = Visibility.Collapsed;
            WindowSurface.IsEnabled = true;
            if (restoreFocus)
                ClearHistoryButton.Focus();
        }
    }
}
#endif
