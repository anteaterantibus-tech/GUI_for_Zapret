using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Zapret.App.Views;
using Zapret.Core;
using Forms = System.Windows.Forms;

namespace Zapret.App;

public partial class MainWindow : Window
{
    private readonly Dictionary<string, UserControl> _views = new();
    private Forms.NotifyIcon? _tray;
    private bool _exiting;
    private bool _trayHintShown;
    private string _current = "strategies";

    public MainWindow()
    {
        InitializeComponent();
        Title = AppInfo.DisplayName;

        AppState.Init();
        Icon = LoadImageSource();
        BuildTrayIcon();
        UiHeartbeat.Start(Dispatcher);

        AppState.StatusChanged += OnStatusChanged;
        AppState.AutoSwitchNotice += OnAutoSwitchNotice;
        Loaded += OnLoaded;
        Closing += OnClosing;
        SourceInitialized += (_, _) => WindowChrome.UseThemeTitleBar(this, ThemeManager.Current == AppTheme.Dark);
        StartShowWindowListener();
        RefreshStatus();
    }

    /// <summary>Lets a second launch bring this window back from the tray instead of doing nothing.</summary>
    private void StartShowWindowListener()
    {
        var handle = App.ShowEvent;
        if (handle is null) return;

        var thread = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    if (!handle.WaitOne(TimeSpan.FromSeconds(5))) continue;
                    Dispatcher.BeginInvoke(new Action(RestoreWindow));
                }
                catch
                {
                    return;
                }
            }
        })
        {
            IsBackground = true,
            Name = "show-window-listener"
        };
        thread.Start();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        AppLog.Info("OnLoaded: старт");
        VersionText.Text = $"{AppInfo.DisplayName} {AppInfo.DisplayVersion}";

        if (AppState.Paths is null)
        {
            var choice = MessageBox.Show(
                "Есть ли у вас уже папка со сборкой zapret?\n\n" +
                "Да - указать существующую папку.\n" +
                "Нет - скачать официальную сборку в выбранное место.\n" +
                "Отмена - настроить позже.\n\n" +
                "Для скачивания выбирайте путь без кириллицы, например C:\\zapret2.",
                "Первый запуск", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);

            if (choice == MessageBoxResult.Yes)
            {
                AskForFolder();
            }
            else if (choice == MessageBoxResult.No)
            {
                var folder = AskDownloadFolder();
                if (folder is not null) await DownloadFreshBuildAsync(folder);
            }
        }

        Navigate(AppState.Paths is null ? "settings" : "strategies");
        AppLog.Info("OnLoaded: навигация выполнена");
        RefreshStatus();

        if (AppState.Settings.CheckShellUpdatesOnStart &&
            !Environment.GetCommandLineArgs().Contains("--minimized"))
        {
            _ = CheckShellUpdatesAsync(false);
        }

        if (AppState.Paths is not null && !AppState.Settings.HasSeenGuide && !Environment.GetCommandLineArgs().Contains("--minimized"))
        {
            Navigate("guide");
        }

        var pageArg = Environment.GetCommandLineArgs().FirstOrDefault(a => a.StartsWith("--page=", StringComparison.OrdinalIgnoreCase));
        if (pageArg is not null) Navigate(pageArg["--page=".Length..]);

        if (Environment.GetCommandLineArgs().Contains("--minimized") && AppState.Settings.MinimizeToTray)
        {
            Hide();
        }

        _ = AppState.RefreshServiceStateAsync();

        if (AppState.Settings.AutoStartStrategy && !AppState.IsRunning && AppState.Selected is not null)
        {
            try
            {
                await AppState.StartAsync();
                RefreshStatus();
            }
            catch (Exception ex)
            {
                ShowError(ex.Message);
            }
        }

        if (AppState.Settings.CheckUpdatesOnStart)
        {
            _ = CheckUpdatesInBackgroundAsync();
        }
    }

    private async Task CheckUpdatesInBackgroundAsync()
    {
        try
        {
            var release = await AppState.Updater.GetLatestReleaseAsync();
            if (release is null) return;

            AppState.Settings.LastUpdateCheckUtc = DateTime.UtcNow.ToString("O");
            AppState.Settings.Save();

            var installed = AppState.InstalledVersion;
            if (installed is null) return;
            if (UpdateService.CompareVersions(release.Tag, installed) <= 0) return;
            if (string.Equals(AppState.Settings.SkippedVersion, release.Tag, StringComparison.OrdinalIgnoreCase)) return;

            var majorChange = UpdateService.IsMajorChange(installed, release.Tag);
            var canAutoInstall = AppState.Settings.AutoInstallUpdates &&
                                 AppState.Paths is not null &&
                                 !AppState.Busy &&
                                 AppState.ServiceStateValue != ServiceState.Pending;

            // A major jump (1.x -> 2.x) replaces the engine, so it is never
            // installed silently in the background. The user installs it from
            // the Updates page after reading what happens to the lists.
            if (majorChange)
            {
                NavUpdate.Content = "Обновления  •";
                ShowStatus($"Доступна версия zapret {release.Tag}: смена движка. Откройте «Обновления», списки сохранятся.");
                return;
            }

            if (canAutoInstall)
            {
                ShowStatus($"Найдена версия {release.Tag}: автоматическая установка...");
                var log = new Progress<string>(ShowStatus);
                var outcome = await UpdateCoordinator.InstallAsync(release, AppState.Paths!, UpdateCoordinator.BuildOptions(), log);

                if (outcome.Success)
                {
                    ShowStatus($"Сборка обновлена до {outcome.NewVersion}. Резервная копия: {outcome.BackupPath}");
                    _tray?.ShowBalloonTip(4000, "Zapret Control", $"Сборка zapret обновлена до {outcome.NewVersion}.", Forms.ToolTipIcon.Info);
                    _views.Clear();
                    Navigate(_current);
                    RefreshStatus();
                }
                else
                {
                    ShowStatus("Обновление не установлено: " + outcome.Message);
                    _tray?.ShowBalloonTip(4000, "Zapret Control", "Не удалось установить обновление: " + outcome.Message, Forms.ToolTipIcon.Warning);
                }
                return;
            }

            NavUpdate.Content = "Обновления  •";
            ShowStatus($"Доступна новая версия zapret {release.Tag} (установлена {installed}). Откройте «Обновления».");
        }
        catch
        {
            // offline is not an error worth interrupting the user
        }
    }

    // ---------- navigation ----------

    private void Nav_Click(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton { Tag: string key }) Navigate(key);
    }

    private void Navigate(string key)
    {
        _current = key;

        foreach (var toggle in NavPanel.Children.OfType<ToggleButton>())
            toggle.IsChecked = string.Equals(toggle.Tag as string, key, StringComparison.Ordinal);

        if (!_views.TryGetValue(key, out var view))
        {
            view = key switch
            {
                "test" => new TestView(),
                "diagnostics" => new DiagnosticsView(),
                "lists" => new ListsView(),
                "update" => new UpdateView(),
                "guide" => new GuideView(),
                "settings" => new SettingsView(),
                _ => new StrategiesView()
            };
            _views[key] = view;
        }

        ContentHost.Content = view;
        if (view is IRefreshableView refreshable) refreshable.RefreshView();

        if (key == "guide" && !AppState.Settings.HasSeenGuide)
        {
            AppState.Settings.HasSeenGuide = true;
            AppState.Settings.Save();
        }

        if (key != "update") NavUpdate.Content = "Обновления";
    }

    public void NavigateTo(string key) => Navigate(key);

    // ---------- status ----------

    private void OnStatusChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(RefreshStatus);
            return;
        }
        RefreshStatus();
    }

    private void OnAutoSwitchNotice(string message)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            ShowStatus(message);
            _tray?.ShowBalloonTip(5000, "Автопереключение", message, Forms.ToolTipIcon.Warning);
        }));
    }

    private void RefreshStatus()
    {
        var manualRunning = AppState.IsRunning;
        var serviceRunning = AppState.ServiceStateValue == ServiceState.Running && AppState.ServiceBelongsToRoot;
        var foreignService = AppState.ServiceStateValue == ServiceState.Running && !AppState.ServiceBelongsToRoot;
        var active = manualRunning || serviceRunning || foreignService;

        StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, active ? "AccentBrush" : "DangerBrush");
        StatusText.Text = active ? "Работает" : "Остановлено";

        var activeName = serviceRunning
            ? AppState.ServiceStrategyName ?? AppState.Selected?.Name
            : manualRunning
                ? AppState.Runner?.CurrentStrategy
                : AppState.Selected?.Name;

        StatusStrategy.Text = foreignService && !manualRunning
            ? "Стратегия: другая установка"
            : "Стратегия: " + (activeName ?? "не выбрана");
        if (AppState.Busy && manualRunning && activeName is not null)
            StatusStrategy.Text = "Тест: " + activeName;
        StatusStrategy.ToolTip = AppState.Selected?.Note;

        StatusExtra.Text = serviceRunning
            ? "Служба: работает"
            : foreignService
                ? "Служба: другая папка"
                : manualRunning
                    ? "Ручной запуск"
                    : AppState.ServiceStateValue switch
                    {
                        ServiceState.Stopped => "Служба остановлена",
                        ServiceState.Pending => "Служба перезапускается",
                        ServiceState.NotInstalled => "Служба не установлена",
                        _ => "Служба: неизвестное состояние"
                    };

        ToggleRunButton.Content = active ? "Выключить" : "Включить";
        ToggleRunButton.IsEnabled = !foreignService && !AppState.Busy;
        ToggleRunButton.ToolTip = foreignService
            ? "Служба zapret запущена из другой папки. Остановите её в той установке."
            : active
                ? "Остановить обход и снять автозапуск."
                : "Включить обход и добавить его в автозапуск.";

        // The single toggle above already installs and removes the service.
        // Keep the old separate service buttons hidden so there is one control.
        SidebarRemoveServiceButton.Visibility = Visibility.Collapsed;
        SidebarInstallServiceButton.Visibility = Visibility.Collapsed;
        SidebarInstallServiceButton.IsEnabled = false;

        FooterService.Text = serviceRunning || foreignService ? "Автозапуск включён" : "";

        if (AppState.Paths is null)
        {
            FooterText.Text = "Сборка zapret не найдена: укажите папку в настройках";
        }
        else
        {
            var uptime = AppState.Runner?.StartedAt is { } started
                ? $"   |   работает {(DateTime.Now - started).ToString(@"hh\:mm\:ss")}"
                : "";
            FooterText.Text = $"zapret {AppState.InstalledVersion ?? "?"}   |   {AppState.Paths.Root}{uptime}";
        }

        if (!WindowsProcess.IsElevated) FooterService.Text = "Нет прав администратора";

        if (AppState.Runner is not null)
            Title = $"{AppInfo.DisplayName} - {(active ? activeName ?? "работает" : "остановлено")}";
    }

    public void ShowStatus(string message) => FooterText.Text = message;

    // ---------- actions ----------

    private async void ToggleRun_Click(object sender, RoutedEventArgs e)
    {
        if (AppState.Busy)
        {
            AppState.CancelCurrentOperation?.Invoke();
            ShowStatus("Операция отменяется...");
            return;
        }

        var serviceRunning = AppState.ServiceStateValue == ServiceState.Running && AppState.ServiceBelongsToRoot;
        var foreignService = AppState.ServiceStateValue == ServiceState.Running && !AppState.ServiceBelongsToRoot;
        if (foreignService)
        {
            ShowError("Служба zapret запущена из другой папки. Остановите её в той установке.");
            return;
        }

        var active = AppState.IsRunning || serviceRunning || AppState.ServiceBelongsToRoot;

        if (active)
        {
            try
            {
                ToggleRunButton.IsEnabled = false;
                UiHeartbeat.SetStage("выключение обхода");
                ShowStatus("Выключение и снятие автозапуска...");
                if (AppState.IsRunning) await AppState.StopAsync();
                if (AppState.Service is not null && AppState.ServiceBelongsToRoot)
                    await AppState.Service.UninstallAsync();
                ShowStatus("Обход выключен, автозапуск снят.");
            }
            catch (Exception ex)
            {
                AppLog.Error("Не удалось выключить обход", ex);
                ShowError(ex.Message);
            }
            finally
            {
                await AppState.RefreshServiceStateAsync();
                UiHeartbeat.SetStage("готово");
                RefreshStatus();
            }
            return;
        }

        if (!EnsureReady()) return;
        if (AppState.Service is null || AppState.Paths is null || AppState.Selected is null)
        {
            ShowError("Сначала выберите стратегию и укажите папку сборки.");
            return;
        }

        try
        {
            ToggleRunButton.IsEnabled = false;
            UiHeartbeat.SetStage("включение обхода");
            ShowStatus("Включение и добавление в автозапуск...");
            var ok = await AppState.EnableServiceAsync(AppState.Selected);
            if (ok)
                ShowStatus("Обход включён, автозапуск включён.");
            else
                ShowError("Не удалось включить службу. Проверьте права администратора и журнал.");
        }
        catch (Exception ex)
        {
            AppLog.Error("Не удалось включить обход", ex);
            ShowError(ex.Message);
            ShowStatus("Не удалось включить обход.");
        }
        finally
        {
            await AppState.RefreshServiceStateAsync();
            UiHeartbeat.SetStage("готово");
            RefreshStatus();
        }
    }

    private async void SidebarInstallService_Click(object sender, RoutedEventArgs e)
    {
        if (AppState.Service is null || AppState.Paths is null || AppState.Selected is null)
        {
            ShowError("Сначала выберите стратегию и укажите папку сборки.");
            return;
        }

        try
        {
            SidebarInstallServiceButton.IsEnabled = false;
            ShowStatus("Установка службы: " + AppState.Selected.Name + "...");
            await AppState.StopAsync();
            await AppState.Service.StopOtherAsync();
            AppState.GameFilter.Save(AppState.Paths);
            var ok = await AppState.Service.InstallAsync(AppState.Selected, AppState.GameFilter);
            if (ok)
            {
                ShowStatus("Служба установлена: " + AppState.Selected.Name + ".");
            }
            else
            {
                ShowError("Не удалось установить службу. Проверьте права администратора и журнал.");
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Не удалось установить службу из боковой панели", ex);
            ShowError(ex.Message);
        }
        finally
        {
            await AppState.RefreshServiceStateAsync();
            SidebarInstallServiceButton.IsEnabled = true;
            RefreshStatus();
        }
    }

    private async void SidebarRemoveService_Click(object sender, RoutedEventArgs e)
    {
        if (AppState.Service is null) return;

        var confirm = MessageBox.Show(
            "Убрать службу zapret?\n\n" +
            "Автозапуск отключится, текущий обход остановится. После этого стратегию можно запускать вручную.",
            "Убрать службу",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            SidebarRemoveServiceButton.IsEnabled = false;
            ShowStatus("Удаление службы zapret...");
            await AppState.Service.UninstallAsync();
            ShowInfo("Служба zapret удалена. Автозапуск отключён.");
        }
        catch (Exception ex)
        {
            AppLog.Error("Не удалось удалить службу из боковой панели", ex);
            ShowError(ex.Message);
        }
        finally
        {
            await AppState.RefreshServiceStateAsync();
            SidebarRemoveServiceButton.IsEnabled = true;
            RefreshStatus();
        }
    }

    private bool EnsureReady()
    {
        if (!AppState.Ready)
        {
            ShowError("Сборка zapret не найдена. Укажите папку в настройках.");
            Navigate("settings");
            return false;
        }
        return true;
    }

    public static void ShowError(string message) =>
        MessageBox.Show(message, "Zapret Control", MessageBoxButton.OK, MessageBoxImage.Warning);

    public static void ShowInfo(string message) =>
        MessageBox.Show(message, "Zapret Control", MessageBoxButton.OK, MessageBoxImage.Information);

    private void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        var window = new LogWindow { Owner = this };
        window.Show();
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var path = AppState.Paths?.Root ?? AppPaths.DataDir;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{path}\"")
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
    }

    public void AskForFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Папка со сборкой zapret (bin\\winws2.exe для 2.0 или bin\\winws.exe для 1.x)",
            Multiselect = false
        };

        if (dialog.ShowDialog(this) != true) return;

        if (ContainsCyrillic(dialog.FolderName))
        {
            var proceed = MessageBox.Show(
                "В пути есть кириллица: " + dialog.FolderName + "\n\n" +
                "Приложение поддерживает такие пути, но служба и некоторые стратегии могут работать нестабильно. " +
                "Лучше выбрать папку без русских букв, например C:\\zapret2.\n\n" +
                "Продолжить с этим путём?",
                "Кириллица в пути", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (proceed != MessageBoxResult.Yes) return;
        }

        if (AppState.TrySetRoot(dialog.FolderName, out var message))
        {
            ShowStatus(message);
            AppState.Settings.Save();
            _views.Clear();
            Navigate("strategies");
            RefreshStatus();
        }
        else
        {
            ShowError(message);
        }
    }

    private string? AskDownloadFolder()
    {
        while (true)
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog
            {
                Title = "Куда сохранить zapret (путь без кириллицы, например C:\\zapret2)",
                Multiselect = false
            };
            if (dialog.ShowDialog(this) != true) return null;

            var folder = dialog.FolderName;
            if (ContainsCyrillic(folder))
            {
                ShowError("В пути есть кириллица. Выберите папку без русских букв, например C:\\zapret2.");
                continue;
            }

            if (IsDriveRoot(folder))
            {
                ShowError("Нельзя сохранять сборку в корень диска. Выберите папку, например C:\\zapret2.");
                continue;
            }

            if (Directory.Exists(folder) &&
                Directory.EnumerateFileSystemEntries(folder).Any() &&
                !File.Exists(Path.Combine(folder, "bin", "winws2.exe")) &&
                !File.Exists(Path.Combine(folder, "bin", "winws.exe")))
            {
                var proceed = MessageBox.Show(
                    "Папка не пустая и не похожа на сборку zapret:\n" + folder + "\n\n" +
                    "Продолжить и установить сборку сюда?",
                    "Папка не пустая", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (proceed != MessageBoxResult.Yes) continue;
            }

            return folder;
        }
    }

    private static bool ContainsCyrillic(string path) =>
        path.Any(c => (c >= 'А' && c <= 'я') || c == 'Ё' || c == 'ё');

    private static bool IsDriveRoot(string path)
    {
        var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var root = Path.GetPathRoot(full)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return !string.IsNullOrEmpty(root) && string.Equals(full, root, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// First run without a distribution: downloads the latest zapret-discord-youtube
    /// release and unpacks it into the chosen folder.
    /// </summary>
    private async Task DownloadFreshBuildAsync(string target)
    {
        AppState.Busy = true;
        try
        {
            ShowStatus("Проверка последней сборки zapret...");
            var release = await AppState.Updater.GetLatestReleaseAsync();
            if (release is null)
            {
                ShowError("Не удалось получить список релизов zapret. Проверьте интернет и попробуйте ещё раз.");
                return;
            }

            var download = new Progress<DownloadProgress>(p => ShowStatus(
                p.Percent is { } percent
                    ? $"Скачивание zapret {release.Tag}: {percent:0}%"
                    : $"Скачивание zapret {release.Tag}..."));

            var paths = new ZapretPaths(target);
            Directory.CreateDirectory(target);

            var outcome = await UpdateCoordinator.InstallAsync(
                release,
                paths,
                UpdateCoordinator.BuildOptions(),
                new Progress<string>(ShowStatus),
                download);

            if (!outcome.Success)
            {
                ShowError("Не удалось скачать и установить сборку zapret: " + outcome.Message);
                return;
            }

            ShowStatus($"Сборка zapret {outcome.NewVersion} установлена в {target}");
            ShowInfo($"Сборка zapret {outcome.NewVersion} установлена в:\n{target}\n\n" +
                     "Теперь выберите стратегию или нажмите «Найти лучшую», затем «Применить и включить».");
            _views.Clear();
            Navigate("strategies");
            RefreshStatus();
        }
        catch (Exception ex)
        {
            AppLog.Error("Не удалось скачать сборку zapret", ex);
            ShowError("Не удалось скачать сборку zapret: " + ex.Message);
        }
        finally
        {
            AppState.Busy = false;
        }
    }

    public async Task CheckShellUpdatesAsync(bool manual)
    {
        try
        {
            var release = await AppState.ShellUpdates.GetLatestAsync();
            if (release is null)
            {
                if (manual) ShowError("Не удалось проверить обновления оболочки. Проверьте интернет.");
                return;
            }

            if (!ShellUpdateService.IsNewer(release.Tag, AppInfo.ShellVersion))
            {
                if (manual) ShowInfo($"Установлена последняя версия оболочки: {AppInfo.DisplayVersion}.");
                return;
            }

            if (!manual &&
                string.Equals(AppState.Settings.SkippedShellVersion, release.Tag, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var window = new ShellUpdateWindow(release) { Owner = this };
            if (window.ShowDialog() != true) return;

            switch (window.Choice)
            {
                case ShellUpdateChoice.Skip:
                    AppState.Settings.SkippedShellVersion = release.Tag;
                    AppState.Settings.Save();
                    ShowStatus($"Версия оболочки {release.Version} пропущена.");
                    break;

                case ShellUpdateChoice.UpdateNow:
                    await InstallShellUpdateAsync(release);
                    break;
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Не удалось проверить обновление оболочки", ex);
            if (manual) ShowError(ex.Message);
        }
    }

    private async Task InstallShellUpdateAsync(ShellReleaseInfo release)
    {
        if (AppState.Busy)
        {
            ShowError("Дождитесь завершения текущей операции.");
            return;
        }

        AppState.Busy = true;
        try
        {
            ShowStatus($"Скачивание оболочки {release.Version}...");
            var progress = new Progress<double>(p =>
                ShowStatus($"Скачивание оболочки {release.Version}: {p:P0}"));
            var file = await AppState.ShellUpdates.DownloadAsync(release, progress);

            ShowStatus("Запуск обновления оболочки...");
            ShellUpdater.Launch(file);
            ExitApplication();
        }
        catch (Exception ex)
        {
            AppLog.Error("Не удалось обновить оболочку", ex);
            ShowError("Не удалось обновить оболочку: " + ex.Message);
        }
        finally
        {
            AppState.Busy = false;
        }
    }

    // ---------- tray & window chrome ----------

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        AppLog.Info($"Closing: exiting={_exiting}, tray={AppState.Settings.MinimizeToTray}");
        if (!_exiting && AppState.Settings.MinimizeToTray)
        {
            e.Cancel = true;
            Hide();
            if (!_trayHintShown && _tray is not null)
            {
                _trayHintShown = true;
                _tray.ShowBalloonTip(2500, "Zapret Control", "Приложение свёрнуто в трей. Двойной щелчок откроет окно.", Forms.ToolTipIcon.Info);
            }
            return;
        }

        _tray?.Dispose();
        _tray = null;
        AppState.Runner?.Dispose();
    }

    public void ExitApplication()
    {
        _exiting = true;
        Close();
        Application.Current.Shutdown();
    }

    private void BuildTrayIcon()
    {
        var icon = LoadTrayIcon();
        _tray = new Forms.NotifyIcon
        {
            Icon = icon,
            Visible = true,
            Text = AppInfo.DisplayName
        };

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Открыть", null, (_, _) => RestoreWindow());
        menu.Items.Add("Запустить", null, async (_, _) =>
        {
            try
            {
                await AppState.StartAsync();
            }
            catch (Exception ex)
            {
                ShowError(ex.Message);
            }
        });
        menu.Items.Add("Остановить", null, (_, _) =>
        {
            AppState.Stop();
            Dispatcher.Invoke(RefreshStatus);
        });
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Выход", null, (_, _) => Dispatcher.Invoke(ExitApplication));
        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => RestoreWindow();
    }

    private void RestoreWindow()
    {
        Dispatcher.Invoke(() =>
        {
            Show();
            WindowState = WindowState.Normal;
            Activate();
        });
    }

    private static System.Drawing.Icon LoadTrayIcon()
    {
        try
        {
            var stream = Application.GetResourceStream(new Uri("pack://application:,,,/app.ico"))?.Stream;
            if (stream is not null)
            {
                using (stream)
                {
                    return new System.Drawing.Icon(stream, 32, 32);
                }
            }
        }
        catch
        {
            // fall through to the system icon
        }
        return System.Drawing.SystemIcons.Application;
    }

    private static ImageSource LoadImageSource()
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri("pack://application:,,,/app.ico");
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return Imaging.CreateBitmapSourceFromHIcon(
                System.Drawing.SystemIcons.Application.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        }
    }

}
