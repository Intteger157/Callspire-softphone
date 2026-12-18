#if WINDOWS
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;

namespace Softphone
{
    public partial class LogExportWindow : Window
    {
        private readonly string _filePath;

        public LogExportWindow(string filePath, bool exportedFromFile)
        {
            InitializeComponent();
            _filePath = filePath;
            FileNameText.Text = Path.GetFileName(filePath);
            FolderText.Text = Path.GetDirectoryName(filePath);
            ExportScopeText.Text = exportedFromFile
                ? "Full daily log"
                : "Only entries from the selected tab were exported.";
        }

        private void OpenFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                using var explorer = Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{_filePath}\"",
                    UseShellExecute = true
                });
                OpenErrorText.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
            {
                OpenErrorText.Text = "Could not open File Explorer. The log is saved in the folder shown above.";
                OpenErrorText.Visibility = Visibility.Visible;
            }
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
    }
}
#endif
