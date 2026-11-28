using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Goblin.Contracts.Runtime;
using Goblin.Core.Work;
using K = Goblin.Execution.Kubernetes;

namespace Goblin.Execution;

public sealed class InspectionHost : IInspectionHost, IWorkspaceCheckpointSource
{
    private readonly KubernetesApi _api;
    private readonly SandboxOptions _options;

    public InspectionHost(KubernetesApi api, SandboxOptions options) { _api = api; _options = options; }

    public static string Name(long id) => "inspect-" + id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public static string NamespaceFor(InspectionAllocation session) => Source(session).Namespace;

    private static KubernetesWorkspaceAddress Source(InspectionAllocation session)
    {
        if (KubernetesWorkspaceAddress.TryParse(session.SourceVolume, session.WorkId, out KubernetesWorkspaceAddress? address))
            return address;
        throw new IOException("Unrecognized workspace reference.");
    }

    private static string Core(InspectionAllocation session) => Source(session).Core;

    private static string Sandboxes(InspectionAllocation session) => Source(session).Sandboxes;

    public async Task StartAsync(InspectionAllocation session, CancellationToken token)
    {
        if (!await _api.CreateAsync(Sandboxes(session), Manifest(session, false), token)) return;
        if (await _api.GetAsync<K.PersistentVolumeClaim>(Core(session) + "/persistentvolumeclaims/" + Source(session).Name, token) is null)
            throw new IOException("Saved workspace is unavailable.");
    }

    public async Task<InspectionObservation> ObserveAsync(InspectionAllocation session, CancellationToken token)
    {
        string name = Name(session.Id);
        K.Pod? pod = await _api.GetAsync<K.Pod>(Core(session) + "/pods/" + name, token);
        if (pod is null)
        {
            K.Sandbox? sandbox = await _api.GetAsync<K.Sandbox>(Sandboxes(session) + "/" + name, token);
            return sandbox?.Spec.OperatingMode == K.SandboxOperatingMode.Running ? InspectionObservation.Pending : InspectionObservation.Missing;
        }
        string phase = pod.Status?.Phase ?? "Pending";
        if (phase == "Running") return InspectionObservation.Running;
        if (phase is "Failed" or "Succeeded") return InspectionObservation.Failed;
        if (pod.Status?.InitContainerStatuses is { } statuses)
            foreach (K.ContainerStatus status in statuses)
                if (status.State?.Terminated?.ExitCode is > 0) return InspectionObservation.Failed;
        return InspectionObservation.Pending;
    }

    public async Task StopAsync(InspectionAllocation session, CancellationToken token)
    {
        string name = Name(session.Id);
        await _api.CreateAsync(Sandboxes(session), Manifest(session, true), token);
        await _api.PatchAsync(Sandboxes(session) + "/" + name, SuspendPatch(), token);
    }

    public async Task CopyBundleAsync(InspectionAllocation allocation, Stream output, CancellationToken token)
    {
        KubernetesWorkspaceAddress address = Source(allocation);
        K.Sandbox? workspace = await _api.GetAsync<K.Sandbox>(address.Sandboxes + "/" + address.Name, token);
        if (workspace?.Spec.OperatingMode != K.SandboxOperatingMode.Suspended ||
            await _api.GetAsync<K.Pod>(address.Core + "/pods/" + address.Name, token) is not null)
            throw new IOException("The Work sandbox is still active.");

        try
        {
            using var ready = CancellationTokenSource.CreateLinkedTokenSource(token);
            ready.CancelAfter(TimeSpan.FromSeconds(45));
            await StartReaderAsync(allocation, ready.Token);
            while (true)
            {
                InspectionObservation observation = await ObserveAsync(allocation, ready.Token);
                if (observation == InspectionObservation.Running) break;
                if (observation != InspectionObservation.Pending) throw new IOException("The checkpoint workspace could not be opened.");
                await Task.Delay(250, ready.Token);
            }
            await InspectionFiles.CopyOutputAsync(_api, allocation,
                ["git", "-C", "/workspace/repository", "bundle", "create", "-", "refs/heads/" + GitRepositoryGrant.WorkBranch(allocation.WorkId)],
                output, 128L * 1024 * 1024, token);
        }
        finally
        {
            await StopReaderAsync(allocation, CancellationToken.None);
        }
    }

    private async Task StartReaderAsync(InspectionAllocation allocation, CancellationToken token)
    {
        if (await _api.GetAsync<K.PersistentVolumeClaim>(Core(allocation) + "/persistentvolumeclaims/" + Source(allocation).Name, token) is null ||
            !await _api.CreateAsync(Sandboxes(allocation), Manifest(allocation, false, activeDeadlineSeconds: 120), token))
            throw new IOException("The retained checkpoint workspace is unavailable.");
    }

    public async Task StopReaderAsync(InspectionAllocation allocation, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        await StopAsync(allocation, deadline.Token);
        while (await _api.GetAsync<K.Pod>(Core(allocation) + "/pods/" + Name(allocation.Id), deadline.Token) is not null)
            await Task.Delay(250, deadline.Token);
    }

    public K.Sandbox Manifest(InspectionAllocation session, bool suspended, long? activeDeadlineSeconds = null)
    {
        string name = Name(session.Id);
        var volumes = new List<K.SandboxVolume>
        {
            new()
            {
                Name = "workspace",
                VolumeClaim = new() { ClaimName = Source(session).Name, ReadOnly = true }
            },
            new() { Name = "temporary", EmptyDir = new() { SizeLimit = "128Mi" } }
        };
        return new K.Sandbox
        {
            ApiVersion = "agents.x-k8s.io/v1beta1",
            Kind = "Sandbox",
            Metadata = new() { Name = name, Namespace = NamespaceFor(session) },
            Spec = new()
            {
                OperatingMode = suspended ? K.SandboxOperatingMode.Suspended : K.SandboxOperatingMode.Running,
                ShutdownPolicy = K.SandboxShutdownPolicy.Retain,
                Service = false,
                PodTemplate = new()
                {
                    Metadata = new() { Labels = new() { ["app"] = "goblin-inspection" } },
                    Spec = new()
                    {
                        MountServiceAccountToken = false,
                        RestartPolicy = "Never",
                        ActiveDeadlineSeconds = activeDeadlineSeconds,
                        TerminationGraceSeconds = 2,
                        SecurityContext = new()
                        {
                            RunAsNonRoot = true,
                            RunAsUser = 1000,
                            RunAsGroup = 1000,
                            SeccompProfile = new() { Type = "RuntimeDefault" }
                        },
                        Containers =
                        [
                            new()
                            {
                                Name = "inspect", Image = _options.Image,
                                Command = ["sleep", "infinity"], WorkingDir = "/workspace/repository",
                                SecurityContext = new()
                                {
                                    AllowPrivilegeEscalation = false, ReadOnlyRoot = true,
                                    Capabilities = new() { Drop = ["ALL"] }
                                },
                                Resources = new()
                                {
                                    Requests = new() { ["cpu"] = "10m", ["memory"] = "32Mi" },
                                    Limits = new() { ["cpu"] = "500m", ["memory"] = "256Mi" }
                                },
                                VolumeMounts =
                                [
                                    new() { Name = "workspace", MountPath = "/workspace", ReadOnly = true },
                                    new() { Name = "temporary", MountPath = "/tmp" }
                                ]
                            }
                        ],
                        Volumes = volumes
                    }
                }
            }
        };
    }

    private static K.SandboxSuspendPatch SuspendPatch() => new()
    {
        Spec = new() { OperatingMode = K.SandboxSuspendMode.Suspended }
    };
}
