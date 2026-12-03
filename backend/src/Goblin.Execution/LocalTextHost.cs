using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Goblin.Contracts;
using Goblin.Contracts.Runtime;
using Goblin.Core.Work;
using Env = Goblin.Contracts.Configuration.EnvironmentVariables;

namespace Goblin.Execution;

public sealed class TextHostOptions
{
    public TextHostOptions(string directory, string codexHome, string codexCommand, string workerAssembly,
        string dotnetCommand = "dotnet")
    {
        Directory = directory;
        CodexHome = codexHome;
        CodexCommand = codexCommand;
        WorkerAssembly = workerAssembly;
        DotnetCommand = dotnetCommand;
    }

    public string Directory { get; init; }

    public string CodexHome { get; init; }

    public string CodexCommand { get; init; }

    public string WorkerAssembly { get; init; }

    public string DotnetCommand { get; init; }
}

public sealed class WorkerInput
{
    public WorkerInput(WorkSnapshot work, string codexHome, string codexCommand)
    {
        Work = work;
        CodexHome = codexHome;
        CodexCommand = codexCommand;
    }

    public WorkSnapshot Work { get; init; }

    public string CodexHome { get; init; }

    public string CodexCommand { get; init; }

    public string? SandboxImage { get; init; }
}

// No agent sandbox is allocated for text-only work. This independent worker has
// tools disabled and receives an allowlisted environment, never DB credentials.
// Its journal survives the browser and web process. Repository work uses the
// sandbox host, never this host.
public sealed class LocalTextHost : IExecutionHost, ILocalExecutionSteering
{
    private readonly TextHostOptions _options;

    public LocalTextHost(TextHostOptions options) => _options = options;

    public RuntimeCapabilities[] Capabilities => [new(RuntimeIds.Codex, true, false, true, false, false)];

    public string EnvironmentFor(long workId, long attemptId) => "text/" + attemptId.ToString(CultureInfo.InvariantCulture);

    private string DirectoryFor(WorkSnapshot work) => Path.Combine(_options.Directory, work.Attempts[^1].Id.ToString(CultureInfo.InvariantCulture) + (work.Attempts[^1].TurnNumber == 1 ? "" : "-turn-" + work.Attempts[^1].TurnNumber));

    public async Task StartAsync(WorkSnapshot work, CancellationToken token)
    {
        if (work.Attempts[^1].Target.GitRepository is not null && !work.Attempts[^1].ReasoningOnly) throw new InvalidOperationException("Repository execution requires an agent sandbox.");
        string directory = DirectoryFor(work);
        Directory.CreateDirectory(directory);
        using FileStream gate = await GateAsync(directory, token);
        if (File.Exists(Path.Combine(directory, "reserved"))) return;
        // The persistent reservation is a tombstone as well as a start fence.
        using (File.Create(Path.Combine(directory, "reserved"))) { }
        await ExecutionFiles.WriteAsync(Path.Combine(directory, "input.json"),
            new WorkerInput(work, _options.CodexHome, _options.CodexCommand), token);
        var start = new ProcessStartInfo(_options.DotnetCommand)
        {
            UseShellExecute = false,
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.Environment.Clear();
        start.Environment[Env.Path] = Environment.GetEnvironmentVariable(Env.Path);
        start.Environment[Env.Lang] = "C.UTF-8";
        start.ArgumentList.Add(_options.WorkerAssembly);
        start.ArgumentList.Add("--execute");
        start.ArgumentList.Add(directory);
        using Process process = Process.Start(start) ?? throw new IOException("Worker did not start.");
        await ExecutionFiles.WriteAsync(Path.Combine(directory, "process.json"),
            ProcessIdentity.Capture(process), token);
        // The worker never emits upstream details. Drain anyway to avoid pipes
        // preventing completion; disposal of the Process handle does not kill it.
        _ = DrainAsync(process.StandardOutput);
        _ = DrainAsync(process.StandardError);
    }

    public async Task<ExecutionObservation> ObserveAsync(WorkSnapshot work, bool stop, CancellationToken token) =>
        (await ObserveCoreAsync(work, stop, token)) with { TurnNumber = work.Attempts[^1].TurnNumber };

    private async Task<ExecutionObservation> ObserveCoreAsync(WorkSnapshot work, bool stop, CancellationToken token)
    {
        string directory = DirectoryFor(work);
        Directory.CreateDirectory(directory);
        using FileStream gate = await GateAsync(directory, token);
        ExecutionObservation? result = await ExecutionFiles.ReadAsync<ExecutionObservation>(Path.Combine(directory, "result.json"), token);
        if (result is not null) return result;
        ProcessIdentity? identity = await ExecutionFiles.ReadAsync<ProcessIdentity>(Path.Combine(directory, "process.json"), token);
        if (identity is null)
        {
            // Fence any delayed starter before asserting that nothing can run.
            using (File.Open(Path.Combine(directory, "reserved"), FileMode.OpenOrCreate)) { }
            using (File.Open(Path.Combine(directory, "stopped"), FileMode.OpenOrCreate)) { }
            return new(ObservationKind.Stopped);
        }
        if (!identity.CanObserve()) return new(ObservationKind.Uncertain, Failure: FailureKind.HostUnavailable);
        Process? process = null;
        try
        {
            process = Process.GetProcessById(identity.Pid);
            if (process.HasExited || !identity.Matches(process))
                return await StoppedAsync(directory, token);
            if (stop)
            {
                // Kill the tree and wait for termination; intent alone is not completion.
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(token);
                result = await ExecutionFiles.ReadAsync<ExecutionObservation>(Path.Combine(directory, "result.json"), token);
                return result ?? new(ObservationKind.Stopped);
            }
            return await ExecutionFiles.ReadAsync<ExecutionObservation>(Path.Combine(directory, "progress.json"), token)
                ?? new(ObservationKind.Pending);
        }
        catch (ArgumentException) { return await StoppedAsync(directory, token); }
        catch (FileNotFoundException) { return await StoppedAsync(directory, token); }
        catch (DirectoryNotFoundException) { return await StoppedAsync(directory, token); }
        finally { process?.Dispose(); }
    }

    private static async Task<ExecutionObservation> StoppedAsync(string directory, CancellationToken token) =>
        // The worker may publish its result between the first read and exiting.
        await ExecutionFiles.ReadAsync<ExecutionObservation>(Path.Combine(directory, "result.json"), token)
            ?? new(ObservationKind.Stopped);

    public async Task CleanupAsync(WorkSnapshot work, CancellationToken token)
    {
        // Retain the reservation and result as recovery evidence. Input is a
        // duplicate of persisted context and is no longer needed after capture.
        string directory = DirectoryFor(work);
        if (!Directory.Exists(directory)) return;
        using FileStream gate = await GateAsync(directory, token);
        File.Delete(Path.Combine(directory, "input.json"));
        new TextSteeringChannel(directory).ClearRequests();
    }

    public bool Supports(WorkSnapshot work) => work.Attempts[^1] is { Target.GitRepository: null } or { ReasoningOnly: true };

    public Task<ExecutionSteeringReceipt[]> ReadReceiptsAsync(WorkSnapshot work, CancellationToken token) =>
        new TextSteeringChannel(DirectoryFor(work)).ReadReceiptsAsync(token);

    public void RemoveReceipt(WorkSnapshot work, long messageId) => new TextSteeringChannel(DirectoryFor(work)).RemoveReceipt(messageId);

    public async Task<bool> TrySendAsync(WorkSnapshot work, ExecutionSteeringTurn turn, ExecutionSteeringMessage message, CancellationToken token)
    {
        string directory = DirectoryFor(work);
        if (!Directory.Exists(directory)) return false;
        using FileStream gate = await GateAsync(directory, token);
        if (File.Exists(Path.Combine(directory, "result.json")) || File.Exists(Path.Combine(directory, "stopped"))) return false;
        await new TextSteeringChannel(directory).SendAsync(turn, message, token);
        return true;
    }

    public static async Task<FileStream> GateAsync(string directory, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try { return new FileStream(Path.Combine(directory, "gate"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { await Task.Delay(20, token); }
        }
    }

    private static async Task DrainAsync(StreamReader reader)
    {
        try { while (await reader.ReadLineAsync() is not null) { } } catch { }
    }
}
