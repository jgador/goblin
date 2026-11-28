using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Goblin.Application.GitRepositories;
using Goblin.Application.Work;
using Goblin.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Api = Goblin.Web.Http.Contracts;

namespace Goblin.Web;

internal static class WorkEndpoints
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/api/work", ListAsync);
        app.MapGet("/api/work/{id:long}", GetAsync);
        app.MapPost("/api/work/commands", ApplyAsync);
        app.MapPost("/api/identities", ReserveIdentitiesAsync);
        app.MapGet("/api/agents", AgentsAsync);
    }

    private static async Task<IResult> ListAsync(WorkStore store, GitRepositoryOperationStore operations, CancellationToken token)
    {
        WorkView[] views = await store.ListAsync(token);
        ILookup<long, GitRepositoryEffect> effects = (await operations.EffectsAsync([.. views.Select(x => x.Work.Id)], token)).ToLookup(x => x.WorkId);
        return WorkResponse.Json(Array.ConvertAll(views, view => Api.WorkView.WithGitEffects(view, [.. effects[view.Work.Id].Select(Api.GitRepositoryEffect.From)])));
    }

    private static async Task<IResult> GetAsync(long id, WorkStore store, GitRepositoryOperationStore operations, CancellationToken token) =>
        WithEffects(await store.GetAsync(id, token), await operations.EffectsAsync([id], token));

    private static async Task<IResult> ApplyAsync(HttpContext context, WorkStore store, GitRepositoryOperationStore operations)
    {
        Api.WorkCommand command = ApiRequest.Body<Api.WorkCommand>(context, ContractJson.Options);
        // Once accepted, the command has an independent transaction and
        // execution lifecycle. RequestAborted is deliberately not passed.
        WorkView view = await store.ApplyAsync(command.ToApplication());
        return WithEffects(view, await operations.EffectsAsync([view.Work.Id], context.RequestAborted));
    }

    private static IResult WithEffects(WorkView view, GitRepositoryEffect[] effects) =>
        WorkResponse.Json(Api.WorkView.WithGitEffects(view, Array.ConvertAll(effects, Api.GitRepositoryEffect.From)));

    private static async Task<IResult> ReserveIdentitiesAsync(HttpContext context, IdentityStore store, CancellationToken token)
    {
        Api.IdentityRequest request = ApiRequest.Body<Api.IdentityRequest>(context, ContractJson.Options);
        return WorkResponse.Json(Api.ReservedIdentities.From(await store.ReserveAsync(request.ToApplication(), token)));
    }

    private static async Task<IResult> AgentsAsync(WorkStore store, CancellationToken token) =>
        WorkResponse.Json(Array.ConvertAll(await store.AgentsAsync(token), Api.AgentView.From));
}
