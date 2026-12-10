using Zapret.Core;

namespace Zapret.App;

/// <summary>Shared application state: one distribution folder, one winws process, one settings file.</summary>
public static class AppState
{
    public static AppSettings Settings { get; private set; } = new();
    public static ZapretPaths? Paths { get; private set; }
    public static List<Strategy> Strategies { get; private set; } = new();
    public static GameFilter GameFilter { get; set; } = new();
    public static YouTubeWs? YouTubeWs { get; private set; }
    public static WinwsRunner? Runner { get; private set; }
    public static ServiceManager? Service { get; private set; }
    public static UserLists? Lists { get; private set; }
    public static UpdateService Updater { get; } = new();
    public static ShellUpdateService ShellUpdates { get; } = new();
    public static Strategy? Selected { get; private set; }
    public static ServiceState ServiceStateValue { get; private set; } = ServiceState.NotInstalled;

    /// <summary>True when the installed service belongs to this distribution folder.</summary>
    public static bool ServiceBelongsToRoot { get; private set; }

    /// <summary>Display name of the strategy recorded for the installed service.</summary>
    public static string? ServiceStrategyName { get; private set; }

    public static event Action? StatusChanged;
    public static event Action? StrategiesReloaded;

    public static bool Ready => Paths is not null && Runner is not null;
    public static bool IsRunning => Runner?.IsRunning == true;

    /// <summary>True while a strategy test or an update is in progress (they stop winws).</summary>
    public static bool Busy { get; set; }

    /// <summary>Set by the active view so the main window's Stop button cancels a running operation.</summary>
    public static Action? CancelCurrentOperation { get; set; }
    public static string? InstalledVersion => Paths is null ? null : UpdateService.GetInstalledVersion(Paths);

    public static void Init()
    {
        AppPaths.Ensure();
        Settings = AppSettings.Load();

        if (!string.IsNullOrWhiteSpace(Settings.ZapretRoot) && !TrySetRoot(Settings.ZapretRoot!, out _))
        {
            Settings.ZapretRoot = null;
        }

        if (Paths is null)
        {
            var found = ZapretPaths.Discover();
            if (found is not null) TrySetRoot(found.Root, out _);
        }

        if (Settings.Targets.Count == 0)
            Settings.Targets = AppSettings.DefaultTargets();

        StartWatchdog();
    }

    public static bool TrySetRoot(string root, out string message)
    {
        var paths = new ZapretPaths(root);
        if (!paths.IsValid)
        {
            message = "В выбранной папке нет bin\\winws2.exe (Zapret 2) или bin\\winws.exe (Zapret 1.x). Укажите папку, куда распакована сборка zapret.";
            return false;
        }

        Runner?.Dispose();
        Paths = paths;
        Runner = new WinwsRunner(paths, AppPaths.LogsDir);
        Runner.LogLine += _ => StatusChanged?.Invoke();
        Service = new ServiceManager(paths);
        Lists = new UserLists(paths);
        try { Lists.EnsureDefaults(); } catch { /* read-only folder */ }
        GameFilter = GameFilter.Load(paths);
        ReloadYouTubeWs();

        Settings.ZapretRoot = paths.Root;
        Settings.Save();
        ReloadStrategies();
        message = "Папка сборки: " + paths.Root;
        return true;
    }

    /// <summary>Re-reads utils\youtube_ws.enabled and the mode table from service.bat.</summary>
    public static void ReloadYouTubeWs()
    {
        if (Paths is not null) YouTubeWs = Zapret.Core.YouTubeWs.Load(Paths);
    }

    public static void ReloadStrategies()
    {
        if (Paths is null) return;

        Strategies = BatStrategyParser.ParseAll(Paths).ToList();
        Selected = Strategies.FirstOrDefault(s => s.Name.Equals(Settings.LastStrategy, StringComparison.OrdinalIgnoreCase))
                   ?? Strategies.FirstOrDefault();

        if (Selected is not null)
        {
            Settings.LastStrategy = Selected.Name;
        }

        StrategiesReloaded?.Invoke();
        StatusChanged?.Invoke();
    }

    public static void Select(Strategy strategy)
    {
        _autoSwitchTried.Clear();
        Selected = strategy;
        Settings.LastStrategy = strategy.Name;
        Settings.Save();
        StatusChanged?.Invoke();
    }

    public static Strategy? Find(string? name) =>
        name is null ? null : Strategies.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public static async Task RefreshServiceStateAsync()
    {
        if (Service is null || Paths is null) return;
        try
        {
            ServiceStateValue = await Service.GetStateAsync().ConfigureAwait(false);
            ServiceBelongsToRoot = await Service.IsInstalledForAsync(Paths).ConfigureAwait(false);

            var file = ServiceBelongsToRoot
                ? await Service.GetInstalledStrategyAsync().ConfigureAwait(false)
                : null;

            ServiceStrategyName = file is null
                ? null
                : Strategies.FirstOrDefault(s =>
                        s.FileName.Equals(file, StringComparison.OrdinalIgnoreCase) ||
                        Path.GetFileNameWithoutExtension(s.FileName).Equals(file, StringComparison.OrdinalIgnoreCase))?.Name
                  ?? file;
        }
        catch
        {
            ServiceStateValue = ServiceState.Unknown;
            ServiceBelongsToRoot = false;
            ServiceStrategyName = null;
        }
        StatusChanged?.Invoke();
    }

    public static async Task StartAsync(Strategy? strategy = null)
    {
        if (Runner is null) throw new InvalidOperationException("Сборка zapret не найдена.");
        strategy ??= Selected ?? Strategies.FirstOrDefault();
        if (strategy is null) throw new InvalidOperationException("Нет доступных стратегий.");

        Selected = strategy;
        Settings.LastStrategy = strategy.Name;
        Settings.Save();
        await Runner.StartAsync(strategy, GameFilter).ConfigureAwait(false);
        StatusChanged?.Invoke();
    }

    /// <summary>
    /// Applies a strategy as the autostart service: stops the manual runner and
    /// the other engine line, then installs and starts the service.
    /// </summary>
    public static async Task<bool> EnableServiceAsync(Strategy strategy)
    {
        if (Service is null || Paths is null)
            throw new InvalidOperationException("Сборка zapret не найдена.");

        Selected = strategy;
        Settings.LastStrategy = strategy.Name;
        Settings.Save();

        await StopAsync().ConfigureAwait(true);
        await Service.StopOtherAsync().ConfigureAwait(true);
        GameFilter.Save(Paths);
        var ok = await Service.InstallAsync(strategy, GameFilter).ConfigureAwait(true);
        await RefreshServiceStateAsync().ConfigureAwait(true);
        StatusChanged?.Invoke();
        return ok;
    }

    public static void Stop()
    {
        var runner = Runner;
        if (runner is null) return;

        // Killing winws and waiting for WinDivert can take seconds: never do it on the UI thread.
        _ = Task.Run(() =>
        {
            runner.Stop();
            runner.StopAllExternal();
            StatusChanged?.Invoke();
        });
        StatusChanged?.Invoke();
    }

    /// <summary>Stops the bypass and waits for the process to exit. Safe to await from the UI.</summary>
    public static async Task StopAsync()
    {
        var runner = Runner;
        if (runner is null) return;

        await Task.Run(() =>
        {
            runner.Stop();
            runner.StopAllExternal();
        }).ConfigureAwait(true);

        StatusChanged?.Invoke();
    }

    public static async Task<string> RestartBypassAsync()
    {
        if (Paths is null) return "Папка сборки не выбрана.";

        var service = new ServiceManager(Paths);
        if (await service.IsInstalledForAsync(Paths).ConfigureAwait(false))
        {
            // GameFilter and the 2.x YouTube WS profile are baked into the service
            // command line at install time, so a plain restart would keep the old
            // settings. Reinstall the same strategy with the current settings.
            var installedFile = await service.GetInstalledStrategyAsync().ConfigureAwait(false);
            var strategy = Strategies.FirstOrDefault(s =>
                                s.FileName.Equals(installedFile, StringComparison.OrdinalIgnoreCase) ||
                                Path.GetFileNameWithoutExtension(s.FileName).Equals(installedFile, StringComparison.OrdinalIgnoreCase))
                           ?? Selected;

            if (strategy is not null)
            {
                try
                {
                    var ok = await service.InstallAsync(strategy, GameFilter).ConfigureAwait(false);
                    await RefreshServiceStateAsync().ConfigureAwait(false);
                    return ok
                        ? "Служба переустановлена с новыми настройками."
                        : "Не удалось обновить службу.";
                }
                catch (Exception ex)
                {
                    return "Не удалось обновить службу: " + ex.Message;
                }
            }

            var restarted = await service.RestartAsync().ConfigureAwait(false);
            await RefreshServiceStateAsync().ConfigureAwait(false);
            return restarted ? "Служба перезапущена." : "Не удалось перезапустить службу.";
        }

        if (Runner?.IsRunning == true)
        {
            var name = Runner.CurrentStrategy;
            await StopAsync().ConfigureAwait(false);
            var strategy = Find(name) ?? Selected;
            if (strategy is not null)
            {
                await StartAsync(strategy).ConfigureAwait(false);
                return "Стратегия перезапущена.";
            }
        }

        return "Обход не запущен: изменения применятся при следующем запуске.";
    }

    public static IReadOnlyList<ProbeTarget> ActiveTargets() =>
        Settings.Targets.Where(t => t.Enabled).Select(t => t.ToProbeTarget()).ToList();

    // ---------- automatic strategy failover ----------

    public static event Action<string>? AutoSwitchNotice;

    private static CancellationTokenSource? _watchdogCts;
    private static Task? _watchdogTask;
    private static int _autoSwitchFailures;
    private static DateTime _lastAutoSwitchUtc = DateTime.MinValue;
    private static readonly HashSet<string> _autoSwitchTried = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Starts the background watchdog when the setting is on.</summary>
    public static void StartWatchdog()
    {
        if (!Settings.AutoSwitchStrategy) { StopWatchdog(); return; }
        if (_watchdogTask is { IsCompleted: false }) return;

        _watchdogCts = new CancellationTokenSource();
        _watchdogTask = Task.Run(() => WatchdogLoopAsync(_watchdogCts.Token));
    }

    public static void StopWatchdog()
    {
        try { _watchdogCts?.Cancel(); } catch { }
        _watchdogCts?.Dispose();
        _watchdogCts = null;
        _watchdogTask = null;
    }

    private static async Task WatchdogLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var minutes = Math.Clamp(Settings.AutoSwitchIntervalMinutes, 1, 24 * 60);
            try { await Task.Delay(TimeSpan.FromMinutes(minutes), ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }

            try { await CheckAndSwitchAsync(ct).ConfigureAwait(false); }
            catch (Exception ex) { AppLog.Warn("Автопереключение: " + ex.Message); }
        }
    }

    private static async Task CheckAndSwitchAsync(CancellationToken ct)
    {
        if (Busy || !IsBypassActive()) { _autoSwitchFailures = 0; return; }

        var serviceTargets = Settings.Targets
            .Where(t => t.Enabled && !IsControlTarget(t))
            .Take(3)
            .Select(t => t.ToProbeTarget())
            .ToList();
        if (serviceTargets.Count == 0) return;

        var prober = new Prober(Settings.ProbeTimeoutSeconds);
        var outcomes = new List<ProbeOutcome>();
        foreach (var target in serviceTargets)
            outcomes.Add(await prober.ProbeAsync(target, ct).ConfigureAwait(false));

        var control = new ProbeTarget("Контроль", "https://www.google.com", "www.google.com");
        var controlOutcome = await prober.ProbeAsync(control, ct).ConfigureAwait(false);

        if (controlOutcome.Status == ProbeStatus.Fail)
        {
            _autoSwitchFailures = 0;
            _autoSwitchTried.Clear();
            AppLog.Info("Автопереключение: контрольный адрес недоступен, сеть или VPN.");
            return;
        }

        if (outcomes.Any(o => o.Status != ProbeStatus.Fail))
        {
            _autoSwitchFailures = 0;
            _autoSwitchTried.Clear();
            return;
        }

        _autoSwitchFailures++;
        AppLog.Warn($"Автопереключение: ошибка {_autoSwitchFailures}/{Math.Max(1, Settings.AutoSwitchFailureLimit)}.");
        if (_autoSwitchFailures < Math.Max(1, Settings.AutoSwitchFailureLimit)) return;

        _autoSwitchFailures = 0;
        await SwitchToNextAsync(ct).ConfigureAwait(false);
    }

    private static bool IsControlTarget(TargetSetting target) =>
        target.Name.Contains("Google", StringComparison.OrdinalIgnoreCase) ||
        target.Name.Contains("DNS", StringComparison.OrdinalIgnoreCase) ||
        (target.Url?.Contains("google.com", StringComparison.OrdinalIgnoreCase) ?? false);

    private static bool IsBypassActive() =>
        IsRunning || (ServiceStateValue == ServiceState.Running && ServiceBelongsToRoot);

    private static async Task SwitchToNextAsync(CancellationToken ct)
    {
        if ((DateTime.UtcNow - _lastAutoSwitchUtc).TotalMinutes < 5) return;

        var ranking = (Settings.LastRanking ?? new List<string>())
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(Math.Max(1, Settings.AutoSwitchTop))
            .ToList();
        if (ranking.Count == 0) return;

        var current = Selected?.Name;
        var nextName = ranking.FirstOrDefault(n =>
            !string.Equals(n, current, StringComparison.OrdinalIgnoreCase) &&
            !_autoSwitchTried.Contains(n));

        if (nextName is null)
        {
            AutoSwitchNotice?.Invoke("Автопереключение: все стратегии из топ-" + ranking.Count + " проверены, ни одна не помогла.");
            return;
        }

        var next = Find(nextName);
        if (next is null) return;

        _autoSwitchTried.Add(nextName);
        var wasService = ServiceStateValue == ServiceState.Running && ServiceBelongsToRoot;
        _lastAutoSwitchUtc = DateTime.UtcNow;
        AppLog.Warn($"Автопереключение: {current ?? "?"} -> {next.Name}.");
        AutoSwitchNotice?.Invoke($"Стратегия {(current ?? "?")} не работает, включаю {next.Name}.");

        if (wasService)
            await EnableServiceAsync(next).ConfigureAwait(false);
        else
            await StartAsync(next).ConfigureAwait(false);

        await RefreshServiceStateAsync().ConfigureAwait(false);
        RaiseStatus();
    }

    public static void RaiseStatus() => StatusChanged?.Invoke();
}
