using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Goblin.Application.Work;
using Goblin.Application.Workspaces;
using Goblin.Contracts;
using Goblin.Contracts.Runtime;
using Goblin.Core.Work;
using Goblin.Execution;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

using Api = Goblin.Web.Http.Contracts;

namespace Goblin.Web;

internal sealed class WorkspaceEndpoints
{
    private readonly bool _gitRepositoryListener;

    public WorkspaceEndpoints(bool gitRepositoryListener) => _gitRepositoryListener = gitRepositoryListener;

    public void Map(WebApplication app)
    {
        app.MapGet("/api/work/{id:long}/workspace", GetAsync);
        app.MapGet("/api/work/{id:long}/changes", ChangesAsync);
        if (_gitRepositoryListener)
        {
            app.MapPost("/api/work/{id:long}/workspace/sessions", OpenAsync);
            app.MapPost("/api/work/{id:long}/workspace/sessions/{session:long}/stop", StopAsync);
            app.MapGet("/api/work/{id:long}/workspace/sessions/{session:long}/files", FilesAsync);
            app.MapGet("/api/work/{id:long}/workspace/sessions/{session:long}/terminal", TerminalAsync);
            app.MapPost("/api/work/{id:long}/runs/{run:long}/diagnostics", DiagnosticsAsync);
        }
    }

    private static async Task<IResult> DiagnosticsAsync(long id, long run, WorkStore workStore, IdentityStore identities,
        InspectionStore sessions, KubernetesApi api, CancellationToken token)
    {
        WorkSnapshot work = (await workStore.GetAsync(id, token)).Work;
        if (!WorkWorkspace.RetainsVolume(work.Status) || work.Workspace is null)
            return Results.NotFound();
        AttemptSnapshot? attempt = work.Attempts.SingleOrDefault(x => x.Id == run && x.Target.GitRepository is not null);
        if (attempt is null) return Results.NotFound();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        InspectionView[] known = await sessions.ListAsync(id, deadline.Token);
        InspectionView? current = known.FirstOrDefault(x => x.State == InspectionState.Available);
        long? opened = null;
        try
        {
            if (current is null)
            {
                long sessionId = (await identities.ReserveAsync(new([IdentityKind.Inspection]), token)).Ids[0];
                current = await sessions.OpenAsync(id, sessionId, work.Workspace.AttemptId, CancellationToken.None);
                opened = sessionId;
            }
            while (current.State is InspectionState.Queued or InspectionState.Starting)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(500), deadline.Token);
                current = (await sessions.ListAsync(id, deadline.Token)).Single(x => x.Id == current.Id);
            }
            await sessions.RequireAvailableAsync(id, current.Id, deadline.Token);
            InspectionAllocation allocation = await sessions.GetAsync(current.Id, deadline.Token);
            WorkspaceRunDiagnostic[] result = await InspectionFiles.ReadDiagnosticsAsync(api, allocation, run, attempt.TurnNumber, deadline.Token);
            await sessions.RequireAvailableAsync(id, current.Id, deadline.Token);
            return WorkResponse.Json(Array.ConvertAll(result, Api.RunDiagnostic.From));
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new ApplicationFailure("workspace_unavailable");
        }
        catch (IOException)
        {
            throw new ApplicationFailure("workspace_unavailable");
        }
        finally
        {
            if (opened is { } sessionId) await sessions.StopAsync(id, sessionId, CancellationToken.None);
        }
    }

    private static async Task<IResult> ChangesAsync(long id, HttpContext context, WorkspaceCheckpoints checkpoints, CancellationToken token)
    {
        context.Response.Headers.CacheControl = "no-store";
        WorkPatch? patch = await checkpoints.ReadPatchAsync(id, token);
        return patch is null ? Results.NotFound() : WorkResponse.Json(new Api.WorkPatchView(
            Api.WorkspaceCheckpoint.From(patch.Checkpoint), patch.BaseCommitSha, Encoding.UTF8.GetString(patch.Content)));
    }

    private async Task<IResult> GetAsync(long id, WorkspaceCheckpoints checkpoints, InspectionStore sessions, WorkStore store, CancellationToken token)
    {
        await store.GetAsync(id, token);
        return WorkResponse.Json(new Api.WorkspaceView(
            Array.ConvertAll(await checkpoints.ListAsync(id, token), Api.WorkspaceCheckpoint.From),
            Array.ConvertAll(await sessions.ListAsync(id, token), Api.InspectionView.From), _gitRepositoryListener));
    }

    private static async Task<IResult> OpenAsync(long id, HttpContext context, InspectionStore sessions)
    {
        InspectionRequest request = ApiRequest.Body<InspectionRequest>(context, ContractJson.Options);
        return WorkResponse.Json(Api.InspectionView.From(await sessions.OpenAsync(id, request.Id, request.AttemptId, CancellationToken.None)));
    }

    private static async Task<IResult> StopAsync(long id, long session, InspectionStore sessions)
    {
        await sessions.StopAsync(id, session, CancellationToken.None);
        return Results.NoContent();
    }

    private static async Task<IResult> FilesAsync(long id, long session, string? path, InspectionStore sessions, KubernetesApi api, CancellationToken token)
    {
        await sessions.RequireAvailableAsync(id, session, token);
        InspectionAllocation allocation = await sessions.GetAsync(session, token);
        WorkspaceFilesResponse files = await InspectionFiles.ReadAsync(api, allocation, path, token);
        await sessions.RequireAvailableAsync(id, session, token);
        return Results.Json(files);
    }

    private static Task TerminalAsync(long id, long session, HttpContext context, InspectionStore sessions, KubernetesApi api, Workspace workspace) =>
        WorkspaceTerminal.ConnectAsync(context, id, session, sessions, api, workspace);
}
