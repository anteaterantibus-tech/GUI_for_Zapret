using System.Windows;
using Zapret.Core;

namespace Zapret.App.Views;

public enum ShellUpdateChoice
{
    UpdateNow,
    Later,
    Skip
}

public partial class ShellUpdateWindow : Window
{
    public ShellUpdateChoice Choice { get; private set; } = ShellUpdateChoice.Later;

    public ShellUpdateWindow(ShellReleaseInfo release)
    {
        InitializeComponent();

        InstalledText.Text = "Установлена: " + AppInfo.DisplayVersion;
        NewText.Text = "Доступна: " + release.Version;
        NotesText.Text = string.IsNullOrWhiteSpace(release.Body)
            ? "Описание изменений не указано."
            : release.Body;
    }

    private void UpdateNow_Click(object sender, RoutedEventArgs e)
    {
        Choice = ShellUpdateChoice.UpdateNow;
        DialogResult = true;
    }

    private void Later_Click(object sender, RoutedEventArgs e)
    {
        Choice = ShellUpdateChoice.Later;
        DialogResult = true;
    }

    private void Skip_Click(object sender, RoutedEventArgs e)
    {
        Choice = ShellUpdateChoice.Skip;
        DialogResult = true;
    }
}
