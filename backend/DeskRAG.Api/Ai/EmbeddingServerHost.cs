using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using DeskRAG.Api.Ingestion;
using DeskRAG.Api.Options;
using Microsoft.Extensions.Options;

namespace DeskRAG.Api.Ai;

/// <summary>
/// Runs the bundled OpenAI-compatible embeddings server as a child process for as long as DeskRAG runs:
/// starts it with the app, restarts it if it exits, and stops it on shutdown. Enabled by <c>EmbeddingServer:Enabled</c>.
/// </summary>
public sealed class EmbeddingServerHost(
    IOptions<EmbeddingServerOptions> options,
    IHostEnvironment env,
    IHttpClientFactory httpFactory,
    EmbeddingBackfillService backfill,
    ILogger<EmbeddingServerHost> logger) : BackgroundService
{
    private static readonly TimeSpan MaxRestartDelay = TimeSpan.FromMinutes(5);
    private readonly Queue<string> _recentOutput = new();
    private Process? _process;

    /// <summary>
    /// Holds the embedding backfill before any hosted service runs (this host is registered ahead of the worker), so it
    /// does not hit the server while the model is still loading.
    /// </summary>
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        backfill.HoldUntilEndpointReady();
        return base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await SuperviseAsync(stoppingToken);
        }
        finally
        {
            backfill.ReleaseEndpointHold();
        }
    }

    private async Task SuperviseAsync(CancellationToken stoppingToken)
    {
        var o = options.Value;
        var executable = Resolve(o.Executable);
        var model = Resolve(o.ModelFile);
        if (executable is null || model is null)
        {
            logger.LogWarning("Embedding server is enabled but {Missing} was not found ({Path}). Embeddings stay unavailable.",
                executable is null ? "EmbeddingServer:Executable" : "EmbeddingServer:ModelFile",
                executable is null ? o.Executable : o.ModelFile);
            return;
        }

        if (await IsHealthyAsync(o, stoppingToken))
        {
            logger.LogWarning("An embeddings server is already answering on {Url}; using it instead of starting another.", o.BaseUrl);
            return;
        }

        var delay = TimeSpan.FromSeconds(5);
        while (!stoppingToken.IsCancellationRequested)
        {
            var started = Stopwatch.StartNew();
            try
            {
                await RunOnceAsync(o, executable, model, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Embedding server could not be started from {Path}", executable);
            }
            // While the server is down, the backfill falls back to its own retry and backoff.
            backfill.ReleaseEndpointHold();
            if (stoppingToken.IsCancellationRequested) return;

            // A server that ran for a while gets a quick restart; one that keeps failing backs off.
            delay = started.Elapsed > TimeSpan.FromMinutes(2) ? TimeSpan.FromSeconds(5)
                : TimeSpan.FromTicks(Math.Min(MaxRestartDelay.Ticks, delay.Ticks * 2));
            logger.LogWarning("Restarting the embedding server in {Seconds:0} s.", delay.TotalSeconds);
            await Task.Delay(delay, stoppingToken).ContinueWith(_ => { }, TaskScheduler.Default);
        }
    }

    private async Task RunOnceAsync(EmbeddingServerOptions o, string executable, string model, CancellationToken stoppingToken)
    {
        var psi = new ProcessStartInfo(executable)
        {
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in new[] { "-m", model, "--host", o.Host, "--port", o.Port.ToString(), "--alias", o.ModelName })
            psi.ArgumentList.Add(arg);
        foreach (var arg in SplitArguments(o.Arguments)) psi.ArgumentList.Add(arg);

        lock (_recentOutput) _recentOutput.Clear();
        backfill.HoldUntilEndpointReady();
        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => Capture(e.Data);
        process.ErrorDataReceived += (_, e) => Capture(e.Data);
        if (!process.Start()) throw new InvalidOperationException("The process did not start.");
        _process = process;
        ChildProcessJob.Attach(process);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        logger.LogInformation("Embedding server starting (pid {Pid}) on {Url}", process.Id, o.BaseUrl);

        try
        {
            var deadline = Stopwatch.StartNew();
            var ready = false;
            while (!process.HasExited && deadline.Elapsed < TimeSpan.FromSeconds(Math.Max(10, o.StartupTimeoutSeconds)))
            {
                if (await IsHealthyAsync(o, stoppingToken)) { ready = true; break; }
                await Task.Delay(500, stoppingToken);
            }
            if (ready)
            {
                logger.LogInformation("Embedding server ready in {Seconds:0.0} s", deadline.Elapsed.TotalSeconds);
            }
            else if (!process.HasExited)
            {
                logger.LogWarning("Embedding server did not report healthy within {Seconds} s; leaving it running.", o.StartupTimeoutSeconds);
            }
            backfill.ReleaseEndpointHold();

            await process.WaitForExitAsync(stoppingToken);
            logger.LogError("Embedding server exited with code {Code}. Last output:\n{Output}", process.ExitCode, RecentOutput());
        }
        finally
        {
            _process = null;
            Kill(process);
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_process is { } p) Kill(p);
        await base.StopAsync(cancellationToken);
    }

    private void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
                logger.LogInformation("Embedding server stopped.");
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Already gone.
        }
    }

    private async Task<bool> IsHealthyAsync(EmbeddingServerOptions o, CancellationToken ct)
    {
        try
        {
            using var response = await httpFactory.CreateClient("probe").GetAsync($"http://{o.Host}:{o.Port}/health", ct);
            return response.IsSuccessStatusCode;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return false;
        }
    }

    private void Capture(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        logger.LogDebug("[embedding-server] {Line}", line);
        lock (_recentOutput)
        {
            _recentOutput.Enqueue(line);
            while (_recentOutput.Count > 30) _recentOutput.Dequeue();
        }
    }

    private string RecentOutput()
    {
        lock (_recentOutput) return string.Join('\n', _recentOutput);
    }

    /// <summary>Relative paths are looked up next to the executable first, then inside the single-file bundle.</summary>
    private string? Resolve(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (Path.IsPathRooted(path)) return File.Exists(path) ? path : null;
        return new[] { env.ContentRootPath, AppContext.BaseDirectory }
            .Select(root => Path.GetFullPath(Path.Combine(root, path)))
            .FirstOrDefault(File.Exists);
    }

    internal static IEnumerable<string> SplitArguments(string? arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments)) yield break;
        var current = new StringBuilder();
        var quoted = false;
        foreach (var c in arguments)
        {
            if (c == '"') { quoted = !quoted; continue; }
            if (char.IsWhiteSpace(c) && !quoted)
            {
                if (current.Length > 0) { yield return current.ToString(); current.Clear(); }
                continue;
            }
            current.Append(c);
        }
        if (current.Length > 0) yield return current.ToString();
    }
}

/// <summary>
/// On Windows, puts child processes in a job object that is closed when DeskRAG exits, so the child never
/// outlives the app, even after a crash or a forced kill. Elsewhere the normal shutdown path stops it.
/// </summary>
internal static class ChildProcessJob
{
    private static readonly Lazy<IntPtr> Job = new(Create);

    public static void Attach(Process process)
    {
        if (!OperatingSystem.IsWindows() || Job.Value == IntPtr.Zero) return;
        AssignProcessToJobObject(Job.Value, process.Handle);
    }

    private static IntPtr Create()
    {
        if (!OperatingSystem.IsWindows()) return IntPtr.Zero;
        var job = CreateJobObject(IntPtr.Zero, null);
        if (job == IntPtr.Zero) return IntPtr.Zero;
        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION { LimitFlags = JobObjectLimitKillOnJobClose },
        };
        var size = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
        var ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(info, ptr, false);
            SetInformationJobObject(job, JobObjectExtendedLimitInformation, ptr, (uint)size);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
        return job; // Intentionally never closed: the OS closes it when this process ends, which kills the children.
    }

    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JobObjectLimitKillOnJobClose = 0x2000;

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
        public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr hJob, int infoType, IntPtr lpJobObjectInfo, uint cbJobObjectInfoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
}
