#if WINDOWS
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace Softphone
{
    public partial class UpdateAvailableWindow : Window
    {
        private readonly UpdateCheckResult _bundle;
        private UpdateInfo? _updateInfo;
        private Uri? _releasePageUri;
        private readonly string _currentVersion;
        private readonly bool _isMandatory;

        private bool _isDownloading;
        private bool _readyToInstall;
        private string? _downloadedFilePath;
        private CancellationTokenSource? _downloadCts;
        
        public UpdateAvailableWindow(
            UpdateCheckResult bundle,
            string currentVersion)
        {
            EnsureResourcesLoaded();
            InitializeComponent();
            
            NativeWindowAppearanceManager.Attach(this);
            _bundle = bundle;
            _currentVersion = currentVersion;
            _isMandatory = bundle.GitHub?.Mandatory ?? false;
            
            ConfigureSourceButtons();
            LoadUpdateInfo();

            Closing += UpdateAvailableWindow_Closing;
            
            if (_isMandatory)
            {
                Title = UpdateTitleTextBlock.Text = "Update required";
                UpdateMessageTextBlock.Text = "Download and install this required version of Callspire.";
                LaterButton.Visibility = Visibility.Collapsed;
                UpdateCloseButton.Visibility = Visibility.Collapsed;
            }
        }

        private void ConfigureSourceButtons()
        {
            bool hasGitHub = UpdateCheckResult.IsNewerThanCurrent(_bundle.GitHub, _currentVersion);

            GitHubUpdateButton.Visibility = hasGitHub ? Visibility.Visible : Visibility.Collapsed;
        }
        
        /// <summary>
        /// Убеждается, что ресурсы темы загружены в окне
        /// </summary>
        private void EnsureResourcesLoaded()
        {
            try
            {
                // Сначала пытаемся найти ключи через иерархию ресурсов (window -> application -> merged dictionaries).
                if (this.TryFindResource("TextSecondaryBrush") is not null)
                {
                    return;
                }
                if (Application.Current?.TryFindResource("TextSecondaryBrush") is not null)
                {
                    return;
                }
                
                // Если ресурсы не найдены, загружаем их локально в окно.
                var resources = this.Resources ?? new ResourceDictionary();
                this.Resources = resources;
                
                // Проверяем, есть ли уже MergedDictionaries и загруженные темы
                // MergedDictionaries всегда инициализируется автоматически в ResourceDictionary
                var mergedDictionaries = resources.MergedDictionaries;

                // На практике Count может быть > 0, но при этом нужного ключа может не быть
                // (например, только win11-override словарь без базовых brushes).
                if (mergedDictionaries == null)
                {
                    // Best-effort: не будет работать только если ResourceDictionary поврежден/не доступен.
                    return;
                }

                // Загружаем минимум базовые ресурсы, чтобы исключение "Resource ... not found" не появлялось.
                EnsureMergedDictionary(mergedDictionaries, "Themes/FallbackTheme.xaml", logOnFail: true);
                EnsureMergedDictionary(mergedDictionaries, "Themes/DarkTheme.xaml", logOnFail: false);
            }
            catch (Exception ex)
            {
                MainWindow.Log($"[UpdateAvailableWindow] Error ensuring resources loaded: {ex.Message}");
            }
        }

        private void EnsureMergedDictionary(
            System.Collections.Generic.IList<ResourceDictionary> merged,
            string xamlRelativeSource,
            bool logOnFail)
        {
            try
            {
                bool alreadyLoaded = merged.Any(d =>
                    (d.Source?.ToString() ?? "").EndsWith(xamlRelativeSource, StringComparison.OrdinalIgnoreCase));
                if (alreadyLoaded) return;

                merged.Add(new ResourceDictionary { Source = new Uri(xamlRelativeSource, UriKind.Relative) });
            }
            catch (Exception ex)
            {
                if (logOnFail)
                    MainWindow.Log($"[UpdateAvailableWindow] Failed to load {xamlRelativeSource}: {ex.Message}");
            }
        }
        
        private void LoadUpdateInfo()
        {
            try
            {
                var display = _bundle.NewestAvailable(_currentVersion);
                if (display == null)
                    return;

                CurrentVersionTextBlock.Text = _currentVersion.TrimStart('v', 'V');
                LatestVersionTextBlock.Text = display.Version.TrimStart('v', 'V');

                _releasePageUri = display.ReleasePageUri;
                ViewReleaseButton.Visibility = _releasePageUri == null ? Visibility.Collapsed : Visibility.Visible;
            }
            catch (Exception ex)
            {
                MainWindow.Log($"[UpdateAvailableWindow] Error loading update info: {ex.Message}");
            }
        }

        private void ViewReleaseButton_Click(object sender, RoutedEventArgs e)
        {
            if (_releasePageUri == null)
                return;

            try
            {
                Process.Start(new ProcessStartInfo(_releasePageUri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
            }
            catch (Exception ex)
            {
                MainWindow.Log($"[UpdateAvailableWindow] Could not open GitHub release: {ex.Message}");
                CustomMessageBox.Show("Could not open the GitHub release page in your browser.", "Update",
                    MessageBoxButton.OK, MessageBoxImage.Warning, this);
            }
        }

        private void GitHubUpdateButton_Click(object sender, RoutedEventArgs e)
            => BeginDownloadFromSource(_bundle.GitHub);

        private void BeginDownloadFromSource(UpdateInfo? source)
        {
            if (_readyToInstall)
            {
                StartInstaller();
                return;
            }

            if (_isDownloading)
            {
                _downloadCts?.Cancel();
                return;
            }

            if (source == null)
            {
                CustomMessageBox.Show(
                    "This update source is not available.",
                    "Update",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information,
                    this);
                return;
            }

            _updateInfo = source;
            _ = DownloadAndPrepareUpdateAsync();
        }
        
        private void UpdateButton_Click(object sender, RoutedEventArgs e)
            => BeginDownloadFromSource(_updateInfo);

        private void UpdateAvailableWindow_Closing(object? sender, CancelEventArgs e)
        {
            // Если обновление обязательное, не позволяем закрыть окно
            if (_isMandatory && !_readyToInstall)
            {
                e.Cancel = true;
                return;
            }
            
            // If user closes the dialog mid-download, cancel the download gracefully.
            if (_isDownloading)
            {
                _downloadCts?.Cancel();
            }
        }

        private async Task DownloadAndPrepareUpdateAsync()
        {
            string? temporaryPath = null;
            try
            {
                // Проверяем наличие URL для скачивания
                if (_updateInfo == null || string.IsNullOrWhiteSpace(_updateInfo.Url))
                {
                    CustomMessageBox.Show(
                        "Download URL is missing in update information.",
                        "Invalid Update Info",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning,
                        this);
                    return;
                }
                
                string downloadUrl = _updateInfo.Url;
                string? expectedSha256 = _updateInfo.PlatformSha256 ?? _updateInfo.Sha256;
                string fileName = Path.GetFileName(new Uri(downloadUrl).LocalPath);
                if (string.IsNullOrWhiteSpace(fileName))
                {
                    fileName = $"Callspire_{_updateInfo.Version}.exe";
                }

                string targetDir = AppDataHelper.GetUpdatesDirectory();
                string targetPath = Path.Combine(targetDir, fileName);

                temporaryPath = Path.Combine(targetDir, Guid.NewGuid().ToString("N") + ".download");

                _isDownloading = true;
                _downloadCts?.Cancel();
                _downloadCts = new CancellationTokenSource();

                LaterButton.IsEnabled = false;
                GitHubUpdateButton.IsEnabled = false;

                DownloadProgressPanel.Visibility = Visibility.Visible;
                DownloadProgressBar.Value = 0;
                DownloadStatusTextBlock.Text = "Downloading update...";

                var progress = new Progress<double>(p =>
                {
                    DownloadProgressBar.Value = Math.Max(0, Math.Min(100, p));
                    DownloadStatusTextBlock.Text = $"Downloading update... {DownloadProgressBar.Value:0}%";
                });

                // Загружаем файл
                await DownloadFileAsync(downloadUrl, temporaryPath, progress, _downloadCts.Token);
                DownloadStatusTextBlock.Text = "Verifying file integrity...";
                if (!UpdateService.VerifyFileHash(temporaryPath, expectedSha256))
                    throw new InvalidDataException("The installer does not match the SHA-256 digest from GitHub Releases.");

                File.Move(temporaryPath, targetPath, overwrite: true);
                temporaryPath = null;

                _downloadedFilePath = targetPath;
                _readyToInstall = true;

                UpdateMessageTextBlock.Text = "Run the installer to finish updating Callspire.";
                DownloadStatusTextBlock.Text = "Download complete.";
                DownloadProgressBar.Value = 100;

                LaterButton.IsEnabled = true;
                LaterButton.Content = "Close";
                UpdateCloseButton.Visibility = Visibility.Visible;
                GitHubUpdateButton.Visibility = Visibility.Collapsed;

                UpdateButton.Visibility = Visibility.Visible;
                UpdateButton.IsEnabled = true;
            }
            catch (OperationCanceledException)
            {
                // No UI noise for cancellation; just reset state.
                ResetDownloadUi("Download canceled.");
            }
            catch (Exception ex)
            {
                MainWindow.Log($"[UpdateAvailableWindow] Download failed: {ex.Message}");
                ResetDownloadUi("Download failed.");
                CustomMessageBox.Show(
                    $"Failed to download the update:\n\n{ex.Message}",
                    "Download Failed",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error,
                    this);
            }
            finally
            {
                if (temporaryPath != null)
                {
                    try { File.Delete(temporaryPath); }
                    catch (IOException ex) { MainWindow.Log($"[UpdateAvailableWindow] Cleanup failed: {ex.Message}"); }
                }
                _isDownloading = false;
            }
        }
        
        private async Task DownloadFileAsync(
            string downloadUrl,
            string destinationPath,
            IProgress<double> progress,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(downloadUrl))
            {
                throw new InvalidOperationException("Download URL is missing.");
            }

            using var response = await GitHubUpdateService.OpenInstallerDownloadAsync(downloadUrl, cancellationToken);

            long? totalBytes = response.Content.Headers.ContentLength;

            await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var output = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

            var buffer = new byte[81920];
            long totalRead = 0;
            int read;
            while ((read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                totalRead += read;

                if (totalBytes.HasValue && totalBytes.Value > 0)
                {
                    double pct = (double)totalRead / totalBytes.Value * 100.0;
                    progress.Report(pct);
                }
            }

            // If server didn't send length, just mark as complete.
            if (!totalBytes.HasValue)
            {
                progress.Report(100.0);
            }
        }

        private void ResetDownloadUi(string status)
        {
            DownloadProgressPanel.Visibility = Visibility.Collapsed;
            DownloadProgressBar.Value = 0;
            DownloadStatusTextBlock.Text = status;

            LaterButton.IsEnabled = true;
            LaterButton.Content = "Update later";
            GitHubUpdateButton.IsEnabled = true;

            ConfigureSourceButtons();
            UpdateButton.Visibility = Visibility.Collapsed;
            UpdateButton.IsEnabled = true;
        }


        private void StartInstaller()
        {
            try
            {
                if (string.IsNullOrWhiteSpace(_downloadedFilePath) || !File.Exists(_downloadedFilePath))
                {
                    CustomMessageBox.Show(
                        "The downloaded update file is missing. Please download again.",
                        "Update File Missing",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning,
                        this);
                    _readyToInstall = false;
                    UpdateButton.Content = "Download";
                    return;
                }

                if (!UpdateService.VerifyFileHash(_downloadedFilePath, _updateInfo?.Sha256))
                    throw new InvalidDataException("The installer does not match the SHA-256 digest from GitHub Releases.");

                string ext = Path.GetExtension(_downloadedFilePath).ToLowerInvariant();
                if (ext != ".exe" && ext != ".msi")
                {
                    // For now, we only auto-run installers. Zip can be handled later if needed.
                    try
                    {
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = "explorer.exe",
                            Arguments = $"/select,\"{_downloadedFilePath}\"",
                            UseShellExecute = true
                        });
                    }
                    catch (Exception ex)
                    {
                        MainWindow.Log($"[UpdateAvailableWindow] Failed to open explorer: {ex.Message}");
                    }
                    
                    CustomMessageBox.Show(
                        "The update was downloaded. Please install it manually from the opened folder.",
                        "Ready to Install",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information,
                        this);
                    return;
                }

                var psi = new ProcessStartInfo
                {
                    FileName = _downloadedFilePath,
                    // The setup loader requests UAC and retains the original user for the app relaunch.
                    UseShellExecute = true
                };

                Process? process = null;
                try
                {
                    process = Process.Start(psi);
                    if (process == null)
                    {
                        throw new InvalidOperationException("Failed to start the installer process.");
                    }
                }
                catch (InvalidOperationException)
                {
                    throw;
                }
                catch (System.ComponentModel.Win32Exception winEx) when (winEx.NativeErrorCode == 1223)
                {
                    // User cancelled UAC - это нормально, не показываем ошибку
                    MainWindow.Log("[UpdateAvailableWindow] Installation was cancelled by the user (UAC prompt).");
                    return;
                }

                // Close the app so installer can replace files.
                Application.Current.Shutdown();
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                // User cancelled UAC
                MainWindow.Log("[UpdateAvailableWindow] Installation was cancelled by the user (UAC prompt).");
            }
            catch (InvalidCastException castEx)
            {
                MainWindow.Log($"[UpdateAvailableWindow] Invalid cast error: {castEx.Message}");
                MainWindow.Log($"[UpdateAvailableWindow] Stack trace: {castEx.StackTrace}");
                CustomMessageBox.Show(
                    $"Failed to start installer due to a type conversion error.\n\nPlease try running the installer manually:\n{_downloadedFilePath}",
                    "Install Failed",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error,
                    this);
            }
            catch (Exception ex)
            {
                MainWindow.Log($"[UpdateAvailableWindow] Failed to start installer: {ex.Message}");
                MainWindow.Log($"[UpdateAvailableWindow] Exception type: {ex.GetType().Name}");
                MainWindow.Log($"[UpdateAvailableWindow] Stack trace: {ex.StackTrace}");
                CustomMessageBox.Show(
                    $"Failed to start installer:\n\n{ex.Message}\n\nPlease try running the installer manually:\n{_downloadedFilePath}",
                    "Install Failed",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error,
                    this);
            }
        }
        
        private void LaterButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
        
        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            DragMove();
        }
        
        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}


#endif // WINDOWS
