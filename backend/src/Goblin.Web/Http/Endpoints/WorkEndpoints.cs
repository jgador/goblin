using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Goblin.Application.GitRepositories;
using Goblin.Application.Work;
using Goblin.Contracts;
using Goblin.Core.Work;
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

    private static async Task<IResult> ListAsync(WorkStore store, GitRepositoryOperationStore operations, GitHubStore gitHub, CancellationToken token)
    {
        WorkView[] views = await store.ListAsync(token);
        ILookup<long, GitRepositoryEffect> effects = (await operations.EffectsAsync([.. views.Select(x => x.Work.Id)], token)).ToLookup(x => x.WorkId);
        string[] catalog = views.Any(view => CanSuggestRepository(view.Work)) ? await RepositoryNamesAsync(gitHub, token) : [];
        return WorkResponse.Json(Array.ConvertAll(views, view => WithRepositoryDetails(view, effects[view.Work.Id], catalog)));
    }

    private static async Task<IResult> GetAsync(long id, WorkStore store, GitRepositoryOperationStore operations, GitHubStore gitHub, CancellationToken token) =>
        await WithRepositoryDetailsAsync(await store.GetAsync(id, token), operations, gitHub, token);

    private static async Task<IResult> ApplyAsync(HttpContext context, WorkStore store, GitRepositoryOperationStore operations, GitHubStore gitHub)
    {
        Api.WorkCommand command = ApiRequest.Body<Api.WorkCommand>(context, ContractJson.Options);
        // Once accepted, the command has an independent transaction and
        // execution lifecycle. RequestAborted is deliberately not passed.
        WorkView view = await store.ApplyAsync(command.ToApplication());
        return await WithRepositoryDetailsAsync(view, operations, gitHub, context.RequestAborted);
    }

    private static async Task<IResult> WithRepositoryDetailsAsync(WorkView view, GitRepositoryOperationStore operations, GitHubStore gitHub, CancellationToken token)
    {
        GitRepositoryEffect[] effects = await operations.EffectsAsync([view.Work.Id], token);
        string[] catalog = CanSuggestRepository(view.Work) ? await RepositoryNamesAsync(gitHub, token) : [];
        return WorkResponse.Json(WithRepositoryDetails(view, effects, catalog));
    }

    private static Api.WorkView WithRepositoryDetails(WorkView view, IEnumerable<GitRepositoryEffect> effects, string[] catalog)
    {
        string[] candidates = CanSuggestRepository(view.Work) ? GitRepositoryReferences.Find(view.Work, catalog) : [];
        return Api.WorkView.WithRepositoryDetails(view, [.. effects.Select(Api.GitRepositoryEffect.From)],
            candidates.Length > 0 ? candidates : null);
    }

    private static bool CanSuggestRepository(WorkSnapshot work) =>
        (work.Status == WorkStatus.Ready || work.Attention?.Reason == AttentionReason.Failure) &&
        work.Attempts.All(attempt => attempt.Target.GitRepository is null);

    private static async Task<string[]> RepositoryNamesAsync(GitHubStore gitHub, CancellationToken token) =>
        [.. (await gitHub.GitRepositoriesAsync(token)).Select(repository => repository.Name)];

    private static async Task<IResult> ReserveIdentitiesAsync(HttpContext context, IdentityStore store, CancellationToken token)
    {
        Api.IdentityRequest request = ApiRequest.Body<Api.IdentityRequest>(context, ContractJson.Options);
        return WorkResponse.Json(Api.ReservedIdentities.From(await store.ReserveAsync(request.ToApplication(), token)));
    }

    private static async Task<IResult> AgentsAsync(WorkStore store, CancellationToken token) =>
        WorkResponse.Json(Array.ConvertAll(await store.AgentsAsync(token), Api.AgentView.From));
}
