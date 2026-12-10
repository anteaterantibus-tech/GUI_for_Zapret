using Microsoft.Win32;

namespace Zapret.Core;

public enum ServiceState
{
    NotInstalled,
    Stopped,
    Running,
    Pending,
    Unknown
}

/// <summary>
/// Installs the selected strategy as the auto-start Windows service "zapret".
/// Uses the same service name and registry label as upstream service.bat, so
/// both tools see each other, but builds the binPath from structured arguments
/// instead of re-parsing batch text.
/// </summary>
public sealed class ServiceManager
{
    public const string ServiceName = "zapret";

    /// <summary>Service of the other engine line. Only one line may run at a time.</summary>
    public const string OtherServiceName = "zapret1";
    public const string DriverName = "WinDivert";
    public const string StrategyValueName = "zapret-discord-youtube";

    private readonly ZapretPaths _paths;

    public ServiceManager(ZapretPaths paths) => _paths = paths;

    public async Task<ServiceState> GetStateAsync(CancellationToken ct = default)
    {
        var state = await WindowsProcess.GetServiceStateAsync(ServiceName, ct).ConfigureAwait(false);
        return state switch
        {
            null => ServiceState.NotInstalled,
            "RUNNING" => ServiceState.Running,
            "STOPPED" => ServiceState.Stopped,
            "STOP_PENDING" or "START_PENDING" => ServiceState.Pending,
            _ => ServiceState.Unknown
        };
    }

    /// <summary>Strategy file name recorded for the installed service, if any.</summary>
    public Task<string?> GetInstalledStrategyAsync(CancellationToken ct = default)
    {
        // Read the registry directly: reg.exe writes its output in the OEM code
        // page, which corrupts Cyrillic paths when decoded as UTF-8.
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"System\CurrentControlSet\Services\{ServiceName}");
            var value = key?.GetValue(StrategyValueName) as string;
            return Task.FromResult(string.IsNullOrWhiteSpace(value) ? null : value);
        }
        catch
        {
            return Task.FromResult<string?>(null);
        }
    }

    public async Task<bool> InstallAsync(Strategy strategy, GameFilter gameFilter, CancellationToken ct = default)
    {
        if (!WindowsProcess.IsElevated)
            throw new InvalidOperationException("Установка службы требует прав администратора.");

        await UninstallAsync(ct).ConfigureAwait(false);

        var args = WinwsCommandBuilder.BuildArgs(strategy, gameFilter, _paths).ToList();
        // 2.x resolves the lua paths from the executable folder; the service starts
        // in System32, so ask winws2 to chdir to its own directory first.
        if (_paths.IsZapret2) args.Insert(0, "--chdir");

        var binPath = WinwsCommandBuilder.Quote(_paths.WinwsExe) + " " + WinwsCommandBuilder.Join(args);

        var create = await WindowsProcess.ScAsync("create", ServiceName,
            "binPath=", binPath,
            "DisplayName=", "zapret",
            "start=", "auto").ConfigureAwait(false);
        if (!create.Ok) return false;

        await WindowsProcess.ScAsync("description", ServiceName, "Zapret DPI bypass software (Zapret Control)").ConfigureAwait(false);
        await WindowsProcess.RunAsync("reg.exe", new[]
        {
            "add", $@"HKLM\System\CurrentControlSet\Services\{ServiceName}",
            "/v", StrategyValueName, "/t", "REG_SZ", "/d", Path.GetFileNameWithoutExtension(strategy.FileName), "/f"
        }).ConfigureAwait(false);

        var start = await WindowsProcess.ScAsync("start", ServiceName).ConfigureAwait(false);
        return start.Ok || start.Output.Contains("1056", StringComparison.Ordinal); // already running
    }

    /// <summary>ImagePath of the installed service, e.g. "\"C:\zapret\bin\winws2.exe\" --chdir ...".</summary>
    public Task<string?> GetImagePathAsync(CancellationToken ct = default)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"System\CurrentControlSet\Services\{ServiceName}");
            var value = key?.GetValue("ImagePath") as string;
            return Task.FromResult(string.IsNullOrWhiteSpace(value) ? null : value);
        }
        catch
        {
            return Task.FromResult<string?>(null);
        }
    }

    /// <summary>True when the service exists and points to either engine in this distribution.</summary>
    public async Task<bool> IsInstalledForAsync(ZapretPaths paths, CancellationToken ct = default)
    {
        var imagePath = await GetImagePathAsync(ct).ConfigureAwait(false);
        return imagePath is not null &&
               (imagePath.Contains(paths.Winws2Exe, StringComparison.OrdinalIgnoreCase) ||
                imagePath.Contains(paths.LegacyWinwsExe, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Restarts the installed service, used after changing list files.</summary>
    public async Task<bool> RestartAsync(CancellationToken ct = default)
    {
        var state = await GetStateAsync(ct).ConfigureAwait(false);
        if (state is ServiceState.NotInstalled or ServiceState.Unknown) return false;

        await WindowsProcess.ScAsync("stop", ServiceName).ConfigureAwait(false);
        for (var i = 0; i < 40; i++)
        {
            await Task.Delay(250, ct).ConfigureAwait(false);
            if (await GetStateAsync(ct).ConfigureAwait(false) is ServiceState.Stopped) break;
        }

        var start = await WindowsProcess.ScAsync("start", ServiceName).ConfigureAwait(false);
        return start.Ok;
    }

    /// <summary>
    /// Stops the service of the other engine line so winws and winws2 never run
    /// together. Both engines use WinDivert and would break each other's traffic.
    /// </summary>
    public async Task StopOtherAsync(CancellationToken ct = default)
    {
        var state = await WindowsProcess.GetServiceStateAsync(OtherServiceName, ct).ConfigureAwait(false);
        if (state is null) return;

        await WindowsProcess.ScAsync("stop", OtherServiceName).ConfigureAwait(false);
        for (var i = 0; i < 20; i++)
        {
            await Task.Delay(250, ct).ConfigureAwait(false);
            var s = await WindowsProcess.GetServiceStateAsync(OtherServiceName, ct).ConfigureAwait(false);
            if (s is null or "STOPPED") break;
        }
        WindowsProcess.KillAllEngines();
    }

    /// <summary>Stops the service but keeps it installed, used before a strategy test.</summary>
    public async Task<bool> StopAsync(CancellationToken ct = default)
    {
        var state = await WindowsProcess.GetServiceStateAsync(ServiceName, ct).ConfigureAwait(false);
        if (state is null or "STOPPED") return true;

        await WindowsProcess.ScAsync("stop", ServiceName).ConfigureAwait(false);
        for (var i = 0; i < 40; i++)
        {
            await Task.Delay(250, ct).ConfigureAwait(false);
            var s = await WindowsProcess.GetServiceStateAsync(ServiceName, ct).ConfigureAwait(false);
            if (s is null or "STOPPED") break;
        }
        WindowsProcess.KillAllEngines();
        return true;
    }

    public async Task<bool> UninstallAsync(CancellationToken ct = default)
    {        if (!WindowsProcess.IsElevated)
            throw new InvalidOperationException("Удаление службы требует прав администратора.");

        var state = await WindowsProcess.GetServiceStateAsync(ServiceName, ct).ConfigureAwait(false);
        if (state is not null)
        {
            await WindowsProcess.ScAsync("stop", ServiceName).ConfigureAwait(false);
            for (var i = 0; i < 20; i++)
            {
                await Task.Delay(250, ct).ConfigureAwait(false);
                var s = await WindowsProcess.GetServiceStateAsync(ServiceName, ct).ConfigureAwait(false);
                if (s is null or "STOPPED") break;
            }
            await WindowsProcess.ScAsync("delete", ServiceName).ConfigureAwait(false);
        }

        WindowsProcess.KillAllEngines();
        return await WindowsProcess.GetServiceStateAsync(ServiceName, ct).ConfigureAwait(false) is null;
    }

    /// <summary>Removes a leftover WinDivert driver service, a common cause of "nothing works".</summary>
    public async Task<bool> RemoveWinDivertServiceAsync(CancellationToken ct = default)
    {
        foreach (var name in new[] { DriverName, "WinDivert14" })
        {
            await WindowsProcess.ScAsync("stop", name).ConfigureAwait(false);
            await WindowsProcess.ScAsync("delete", name).ConfigureAwait(false);
        }
        await Task.Delay(300, ct).ConfigureAwait(false);
        return await WindowsProcess.GetServiceStateAsync(DriverName, ct).ConfigureAwait(false) is null;
    }
}
