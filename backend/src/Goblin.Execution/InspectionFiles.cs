using System;
using System.Globalization;
using System.IO;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Goblin.Contracts.Runtime;

namespace Goblin.Execution;

public static class InspectionFiles
{
    public static Task<WorkspaceFilesResponse> ReadAsync(KubernetesApi api, InspectionAllocation session, string? path, CancellationToken token)
    {
        string[] command = path is null ? ["dotnet", "/app/Goblin.Web.dll", "--workspace-files"]
            : ["dotnet", "/app/Goblin.Web.dll", "--workspace-files", path];
        return ReadAsync<WorkspaceFilesResponse>(api, session, command, null, token);
    }

    public static Task<WorkspaceRunDiagnostic[]> ReadDiagnosticsAsync(KubernetesApi api, InspectionAllocation session,
        long attemptId, int lastTurn, CancellationToken token) =>
        ReadAsync<WorkspaceRunDiagnostic[]>(api, session, ["dotnet", "/app/Goblin.Web.dll", "--workspace-run-diagnostics",
            attemptId.ToString(CultureInfo.InvariantCulture), lastTurn.ToString(CultureInfo.InvariantCulture)], ExecutionFiles.Json, token);

    private static async Task<T> ReadAsync<T>(KubernetesApi api, InspectionAllocation session, string[] command,
        JsonSerializerOptions? json, CancellationToken token) where T : class
    {
        using var output = new MemoryStream();
        await CopyOutputAsync(api, session, command, output, 8 * 1024 * 1024, token);
        output.Position = 0;
        return await JsonSerializer.DeserializeAsync<T>(output, json, token) ?? throw new IOException("Workspace read failed.");
    }

    internal static async Task CopyOutputAsync(KubernetesApi api, InspectionAllocation session, string[] command,
        Stream output, long maximumBytes, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        using ClientWebSocket socket = await api.ExecAsync(InspectionHost.NamespaceFor(session), InspectionHost.Name(session.Id), "inspect", command, false, deadline.Token);
        using var status = new MemoryStream();
        byte[] buffer = new byte[32768];
        int channel = -1;
        long received = 0;
        while (true)
        {
            ValueWebSocketReceiveResult message = await socket.ReceiveAsync(buffer.AsMemory(), deadline.Token);
            if (message.MessageType == WebSocketMessageType.Close) throw new IOException("Workspace read was interrupted.");
            int offset = 0;
            if (channel == -1 && message.Count > 0) { channel = buffer[0]; offset = 1; }
            if ((received += message.Count) > maximumBytes) throw new IOException("Workspace read exceeds limits.");
            if (message.Count > offset && channel is 1 or 3)
                await (channel == 1 ? output : status).WriteAsync(buffer.AsMemory(offset, message.Count - offset), deadline.Token);
            if (!message.EndOfMessage) continue;
            if (channel == 3)
            {
                WorkspaceExecStatus? result = JsonSerializer.Deserialize<WorkspaceExecStatus>(status.ToArray());
                if (result?.Status != "Success") throw new IOException("Workspace read failed.");
                return;
            }
            channel = -1;
        }
    }
}
